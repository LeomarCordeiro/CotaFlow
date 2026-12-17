using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Amazon;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using CotaFlow.Application;
using CotaFlow.Observability;
using Npgsql;

namespace CotaFlow.Infrastructure;

public sealed class AwsProposalMessagingSettings
{
    public string Region { get; init; } = "us-east-1";
    public string TopicArn { get; init; } = "";
    public string QueueUrl { get; init; } = "";
    public string DeadLetterQueueArn { get; init; } = "";
    public string? ServiceUrl { get; init; }
    public int WaitSeconds { get; init; } = 5;
    private bool UseLocalEndpoint => !string.IsNullOrEmpty(ServiceUrl);

    public bool IsValid()
    {
        if (!Regex.IsMatch(Region, @"\A[a-z]{2}(?:-[a-z]+)+-[0-9]\z") ||
            !Uri.TryCreate(QueueUrl, UriKind.Absolute, out var queue) || !IsPlainUrl(queue) ||
            WaitSeconds is < 1 or > 20)
            return false;

        var queuePath = queue.AbsolutePath;
        if (UseLocalEndpoint)
        {
            if (!TryLocalEndpoint(ServiceUrl!, out var endpoint) || !queue.Scheme.Equals(endpoint.Scheme) ||
                !queue.Authority.Equals(endpoint.Authority, StringComparison.OrdinalIgnoreCase))
                return false;
            var emulatorPrefix = $"/queue/{Region}";
            if (queuePath.StartsWith(emulatorPrefix + "/", StringComparison.Ordinal))
                queuePath = queuePath[emulatorPrefix.Length..];
        }
        else if (queue.Scheme != Uri.UriSchemeHttps || !queue.IsDefaultPort ||
                 !queue.Host.Equals($"sqs.{Region}.{(Region.StartsWith("cn-", StringComparison.Ordinal) ? "amazonaws.com.cn" : "amazonaws.com")}"))
            return false;

        var partition = Region.StartsWith("cn-", StringComparison.Ordinal) ? "aws-cn"
            : Region.StartsWith("us-gov-", StringComparison.Ordinal) ? "aws-us-gov" : "aws";
        return Regex.IsMatch(queuePath, @"\A/[0-9]{12}/[A-Za-z0-9_-]{1,80}\z") &&
            Regex.IsMatch(TopicArn, $@"\Aarn:{partition}:sns:{Region}:[0-9]{{12}}:[A-Za-z0-9_-]{{1,256}}\z") &&
            Regex.IsMatch(DeadLetterQueueArn, $@"\Aarn:{partition}:sqs:{Region}:[0-9]{{12}}:[A-Za-z0-9_-]{{1,80}}\z");
    }

    public static bool TryLocalEndpoint(string value, out Uri endpoint)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.IsLoopback || uri.Host == "localstack") && IsPlainUrl(uri) &&
            uri.Scheme is "http" or "https" && uri.AbsolutePath == "/")
        {
            endpoint = uri;
            return true;
        }
        endpoint = null!;
        return false;
    }

    private static bool IsPlainUrl(Uri uri) =>
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    public AmazonSimpleNotificationServiceClient CreateSns() => !UseLocalEndpoint
        ? new(new AmazonSimpleNotificationServiceConfig
        { RegionEndpoint = RegionEndpoint.GetBySystemName(Region), MaxErrorRetry = 0 })
        : new(new BasicAWSCredentials("test", "test"), new AmazonSimpleNotificationServiceConfig
        { ServiceURL = LocalUrl(), AuthenticationRegion = Region, MaxErrorRetry = 0 });

    public AmazonSQSClient CreateSqs() => !UseLocalEndpoint
        ? new(new AmazonSQSConfig { RegionEndpoint = RegionEndpoint.GetBySystemName(Region), MaxErrorRetry = 0 })
        : new(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig
        { ServiceURL = LocalUrl(), AuthenticationRegion = Region, MaxErrorRetry = 0 });

    private string LocalUrl() => TryLocalEndpoint(ServiceUrl!, out var endpoint)
        ? endpoint.AbsoluteUri : throw new InvalidOperationException("Endpoint local de mensageria inválido.");
}

public sealed class BrokerOperationException(string code, Exception innerException)
    : Exception("Falha na operação do broker de eventos.", innerException)
{
    public string Code { get; } = code;

    internal static async Task<T> ExecuteAsync<T>(string code, int timeoutSeconds,
        Func<CancellationToken, Task<T>> request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try { return await request(timeout.Token); }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is AmazonServiceException or AmazonClientException or HttpRequestException or OperationCanceledException)
        {
            throw new BrokerOperationException(code, error);
        }
    }
}

public sealed class SnsProposalEventPublisher(IAmazonSimpleNotificationService sns, AwsProposalMessagingSettings settings)
    : IProposalEventTransport
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task PublishAsync(ProposalEventMessage message, CancellationToken ct)
    {
        var request = new PublishRequest
        {
            TopicArn = settings.TopicArn,
            Message = JsonSerializer.Serialize(message, Json)
        };
        await BrokerOperationException.ExecuteAsync("SNS01", 8, token => sns.PublishAsync(request, token), ct);
    }
}

public sealed class SqsProposalEventConsumer(IAmazonSQS sqs, AwsProposalMessagingSettings settings,
    PostgresProposalEventInbox inbox) : IProposalEventConsumer
{
    private bool redriveVerified;

    public async Task<DeliveryResult?> ConsumeNextAsync(DeliveryRetryPolicy retry, CancellationToken ct)
    {
        if (!redriveVerified)
        {
            await VerifyRedrivePolicyAsync(ct);
            redriveVerified = true;
        }
        var response = await BrokerOperationException.ExecuteAsync("SQS01", settings.WaitSeconds + 8,
            token => sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = settings.QueueUrl, MaxNumberOfMessages = 1, WaitTimeSeconds = settings.WaitSeconds,
                MessageSystemAttributeNames = ["ApproximateReceiveCount"]
            }, token), ct);
        var queued = response.Messages?.SingleOrDefault();
        if (queued is null)
            return null;

        var count = queued.Attributes?.GetValueOrDefault("ApproximateReceiveCount");
        var attempt = int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var received) && received > 0
            ? received : 1;
        var message = Parse(queued.Body);
        ActivityContext.TryParse(message?.TraceParent, null, true, out var parent);
        using var span = AppTelemetry.Activities.StartActivity("outbox.consume", ActivityKind.Consumer, parent);
        span?.SetTag("messaging.system", "aws_sqs");
        span?.SetTag("messaging.message.id", message?.EventId.ToString());
        span?.SetTag("cotaflow.delivery.attempt", attempt);
        var started = Stopwatch.GetTimestamp();

        DeliveryOutcome? outcome = null;
        string? error = null;
        try
        {
            if (message is not null)
                outcome = await inbox.ApplyExternalAsync(message, ct);
            if (outcome is null)
                error = message is null ? "MSG01" : "MSG02";
        }
        catch (NpgsqlException failure) when (!ct.IsCancellationRequested)
        {
            error = failure.SqlState ?? "PG001";
        }

        if (outcome is null)
        {
            // The broker owns the receive budget and moves unacknowledged messages to its DLQ.
            // Keep the last failed message available for the broker's next receive/redrive.
            var delay = (int)Math.Ceiling(retry.DelayAfter(attempt).TotalSeconds);
            await BrokerOperationException.ExecuteAsync("SQS03", 8, token => sqs.ChangeMessageVisibilityAsync(
                settings.QueueUrl, queued.ReceiptHandle, delay, token), ct);
            span?.SetStatus(ActivityStatusCode.Error);
            span?.SetTag("error.type", error);
        }
        else
        {
            // A failed acknowledgment can cause redelivery after commit. The inbox makes it safe.
            await BrokerOperationException.ExecuteAsync("SQS02", 8,
                token => sqs.DeleteMessageAsync(settings.QueueUrl, queued.ReceiptHandle, token), ct);
        }

        var outcomeTag = outcome switch
        {
            DeliveryOutcome.Consumed => "consumed",
            DeliveryOutcome.Duplicate => "duplicate",
            _ => "retry"
        };
        span?.SetTag("cotaflow.delivery.outcome", outcomeTag);
        AppTelemetry.RecordOutboxDelivery("consume", outcomeTag, Stopwatch.GetElapsedTime(started).TotalMilliseconds, "aws_sqs");
        return new(message?.EventId ?? Guid.Empty, outcome ?? DeliveryOutcome.RetryScheduled, attempt, error);
    }

    private async Task VerifyRedrivePolicyAsync(CancellationToken ct)
    {
        var response = await BrokerOperationException.ExecuteAsync("SQS04", 8, token =>
            sqs.GetQueueAttributesAsync(settings.QueueUrl, ["RedrivePolicy"], token), ct);
        var policy = response.Attributes?.GetValueOrDefault("RedrivePolicy");
        if (policy is not null)
        {
            try
            {
                using var settingsDocument = JsonDocument.Parse(policy);
                var root = settingsDocument.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("deadLetterTargetArn", out var target) && target.ToString() == settings.DeadLetterQueueArn &&
                    root.TryGetProperty("maxReceiveCount", out var limit) &&
                    int.TryParse(limit.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0)
                    return;
            }
            catch (JsonException error) { throw new BrokerOperationException("SQS04", error); }
        }
        throw new BrokerOperationException("SQS04", new InvalidOperationException("Política de redrive ausente ou incompatível."));
    }

    private static ProposalEventMessage? Parse(string? body)
    {
        if (string.IsNullOrEmpty(body) || body.Length > 8192)
            return null;
        try
        {
            var message = JsonSerializer.Deserialize<ProposalEventMessage>(body, SnsProposalEventPublisher.Json);
            return message is not null && message.IsValid() ? message : null;
        }
        catch (JsonException) { return null; }
    }
}
