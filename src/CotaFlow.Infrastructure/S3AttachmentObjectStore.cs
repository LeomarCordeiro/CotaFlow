using System.Net;
using System.Text.RegularExpressions;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using CotaFlow.Application;

namespace CotaFlow.Infrastructure;

public sealed class S3AttachmentSettings
{
    public string Region { get; init; } = "us-east-1";
    public string Bucket { get; init; } = "";
    public string? ServiceUrl { get; init; }

    public bool IsValid() =>
        Regex.IsMatch(Region, @"\A[a-z]{2}(?:-[a-z]+)+-[0-9]\z") &&
        Regex.IsMatch(Bucket, @"\A[a-z0-9][a-z0-9-]{1,61}[a-z0-9]\z") &&
        (string.IsNullOrEmpty(ServiceUrl) || AwsProposalMessagingSettings.TryLocalEndpoint(ServiceUrl, out _));

    public AmazonS3Client CreateClient()
    {
        if (!IsValid())
            throw new InvalidOperationException("Configuração S3 de anexos inválida.");
        if (string.IsNullOrEmpty(ServiceUrl))
            return new(new AmazonS3Config { RegionEndpoint = RegionEndpoint.GetBySystemName(Region), MaxErrorRetry = 0 });
        return new(new BasicAWSCredentials("test", "test"), new AmazonS3Config
        {
            ServiceURL = ServiceUrl, AuthenticationRegion = Region, ForcePathStyle = true, MaxErrorRetry = 0
        });
    }
}

public sealed class S3AttachmentObjectStore(IAmazonS3 client, S3AttachmentSettings settings) : IAttachmentObjectStore
{
    public async Task PutAsync(AttachmentRecord attachment, byte[] content, CancellationToken ct)
    {
        using var deadline = TimeoutToken(ct);
        using var stream = new MemoryStream(content, writable: false);
        try
        {
            await client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = settings.Bucket, Key = Key(attachment), InputStream = stream,
                ContentType = ProposalAttachmentService.ContentType, IfNoneMatch = "*",
                ChecksumSHA256 = Convert.ToBase64String(attachment.Sha256)
            }, deadline.Token);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            // A previous attempt may have reached S3 before the database transaction completed.
            if (!(await GetAsync(attachment, ct)).AsSpan().SequenceEqual(content))
                throw new AttachmentStorageException();
        }
        catch (Exception error) when (StorageFailure(error, ct))
        {
            throw new AttachmentStorageException();
        }
    }

    public async Task<byte[]> GetAsync(AttachmentRecord attachment, CancellationToken ct)
    {
        using var deadline = TimeoutToken(ct);
        try
        {
            using var response = await client.GetObjectAsync(settings.Bucket, Key(attachment), deadline.Token);
            if (response.ContentLength != attachment.SizeBytes)
                throw new AttachmentStorageException();
            var content = new byte[attachment.SizeBytes];
            await response.ResponseStream.ReadExactlyAsync(content, deadline.Token);
            if (await response.ResponseStream.ReadAsync(new byte[1], deadline.Token) != 0)
                throw new AttachmentStorageException();
            return content;
        }
        catch (Exception error) when (StorageFailure(error, ct))
        {
            throw new AttachmentStorageException();
        }
    }

    private static string Key(AttachmentRecord a) => $"proposals/{a.ProposalId:N}/{a.Id:N}.pdf";

    private static CancellationTokenSource TimeoutToken(CancellationToken ct)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }

    private static bool StorageFailure(Exception error, CancellationToken ct) =>
        !ct.IsCancellationRequested && error is AmazonClientException or AmazonServiceException or
            HttpRequestException or IOException or OperationCanceledException;
}
