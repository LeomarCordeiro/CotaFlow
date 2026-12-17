using System.Security.Cryptography;
using System.Text.Json;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using CotaFlow.Api;
using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace CotaFlow.MessagingTests;

public sealed class SnsSqsDeliveryTests
{
    [Fact]
    public async Task Local_broker_delivers_deduplicates_and_redrives_while_outbox_retains_publish_failures()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var configuration = Environment.GetEnvironmentVariable("COTAFLOW_LOCALSTACK_URL");
        Assert.True(configuration is not null &&
            AwsProposalMessagingSettings.TryLocalEndpoint(configuration, out var endpoint) && endpoint.IsLoopback,
            "Execute scripts/test-messaging.ps1 para iniciar um LocalStack descartável em loopback.");
        var db = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("COTAFLOW_TEST_DATABASE_URL"));
        Assert.Equal("cotaflow_test_messaging", db.Database);
        Assert.Equal("127.0.0.1", db.Host);
        await using var source = NpgsqlDataSource.Create(db.ConnectionString);
        var local = new AwsProposalMessagingSettings { ServiceUrl = configuration };
        using var sns = local.CreateSns();
        using var sqs = local.CreateSqs();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var topic = (await sns.CreateTopicAsync($"cotaflow-{suffix}", ct)).TopicArn;
        var dead = (await sqs.CreateQueueAsync($"cotaflow-{suffix}-dlq", ct)).QueueUrl;
        var deadArn = (await sqs.GetQueueAttributesAsync(dead, ["QueueArn"], ct)).QueueARN;
        var queue = (await sqs.CreateQueueAsync(new CreateQueueRequest
        {
            QueueName = $"cotaflow-{suffix}",
            Attributes = new()
            {
                ["VisibilityTimeout"] = "30",
                ["RedrivePolicy"] = JsonSerializer.Serialize(new { deadLetterTargetArn = deadArn, maxReceiveCount = 2 })
            }
        }, ct)).QueueUrl;
        var arn = (await sqs.GetQueueAttributesAsync(queue, ["QueueArn"], ct)).QueueARN;
        await sqs.SetQueueAttributesAsync(queue, new()
        {
            ["Policy"] = JsonSerializer.Serialize(new
            {
                Version = "2012-10-17",
                Statement = new[]
                {
                    new
                    {
                        Effect = "Allow", Principal = new { Service = "sns.amazonaws.com" }, Action = "sqs:SendMessage",
                        Resource = arn, Condition = new { ArnEquals = new Dictionary<string, string> { ["aws:SourceArn"] = topic } }
                    }
                }
            })
        }, ct);
        await sns.SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topic, Protocol = "sqs", Endpoint = arn, Attributes = new() { ["RawMessageDelivery"] = "true" }
        }, ct);

        var settings = new AwsProposalMessagingSettings
        {
            ServiceUrl = configuration, TopicArn = topic, QueueUrl = queue, DeadLetterQueueArn = deadArn, WaitSeconds = 1
        };
        Assert.True(settings.IsValid(), $"URL de fila retornada pelo emulador: {queue}");
        var inbox = new PostgresProposalEventInbox(source);
        var publish = new PostgresProposalEventDelivery(source, new SnsProposalEventPublisher(sns, settings));
        var consume = new SqsProposalEventConsumer(sqs, settings, inbox);
        var retry = new DeliveryRetryPolicy(2, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        var proposal = await CreateProposalAsync(source, ct);
        var eventId = proposal.Change!.Id;
        Assert.Equal(new DeliveryResult(eventId, DeliveryOutcome.Published, 1), await publish.PublishNextAsync(retry, ct));
        // Recreate the ambiguous acknowledgment window by publishing the same committed event again.
        await ScalarAsync(source, "UPDATE cotaflow.proposal_outbox SET published_at = NULL WHERE event_id = @id", eventId, ct);
        Assert.Equal(new DeliveryResult(eventId, DeliveryOutcome.Published, 2), await publish.PublishNextAsync(retry, ct));
        Assert.Equal(new DeliveryResult(eventId, DeliveryOutcome.Consumed, 1), await ReceiveUntilDeliveryAsync(consume, retry, ct));
        Assert.Equal(new DeliveryResult(eventId, DeliveryOutcome.Duplicate, 1), await ReceiveUntilDeliveryAsync(consume, retry, ct));
        Assert.Null(await consume.ConsumeNextAsync(retry, ct));
        Assert.True((bool)(await ScalarAsync(source, """
            SELECT (SELECT count(*) FROM cotaflow.proposal_event_inbox WHERE event_id = @id) = 1
                AND (SELECT count(*) FROM cotaflow.proposal_event_projection WHERE event_id = @id AND proposal_version = 1) = 1
                AND NOT EXISTS (SELECT 1 FROM cotaflow.proposal_event_queue WHERE event_id = @id)
                AND EXISTS (SELECT 1 FROM cotaflow.proposal_outbox WHERE event_id = @id AND published_at IS NOT NULL)
            """, eventId, ct))!);

        var poison = new ProposalEventMessage(Guid.NewGuid(), proposal.Id, 3, "proposal.approved", 1, DateTimeOffset.UtcNow, null);
        var body = JsonSerializer.Serialize(poison, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = body }, ct);
        for (var attempt = 1; attempt <= 2; attempt++)
            Assert.Equal(new DeliveryResult(poison.EventId, DeliveryOutcome.RetryScheduled, attempt, "MSG02"),
                await ReceiveUntilDeliveryAsync(consume, retry, ct));
        var deadMessages = new List<Message>();
        for (var poll = 0; poll < 6 && deadMessages.Count == 0; poll++)
        {
            Assert.Null(await consume.ConsumeNextAsync(retry, ct));
            var received = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            { QueueUrl = dead, WaitTimeSeconds = 1, MaxNumberOfMessages = 1 }, ct);
            if (received.Messages is not null)
                deadMessages.AddRange(received.Messages);
        }
        Assert.Equal(body, Assert.Single(deadMessages).Body);
        Assert.True((bool)(await ScalarAsync(source, """
            SELECT NOT EXISTS (SELECT 1 FROM cotaflow.proposal_event_inbox WHERE event_id = @id)
                AND NOT EXISTS (SELECT 1 FROM cotaflow.proposal_event_projection WHERE event_id = @id)
            """, poison.EventId, ct))!);

        var incompatible = new AwsProposalMessagingSettings
        {
            ServiceUrl = configuration, TopicArn = topic, QueueUrl = queue,
            DeadLetterQueueArn = deadArn + "-other", WaitSeconds = 1
        };
        Assert.Equal("SQS04", (await Assert.ThrowsAsync<BrokerOperationException>(() =>
            new SqsProposalEventConsumer(sqs, incompatible, inbox).ConsumeNextAsync(retry, ct))).Code);

        var missing = new AwsProposalMessagingSettings { ServiceUrl = configuration, TopicArn = topic + "-missing" };
        var failing = new PostgresProposalEventDelivery(source, new SnsProposalEventPublisher(sns, missing));
        var orphan = (await CreateProposalAsync(source, ct)).Change!.Id;
        Assert.Equal(new DeliveryResult(orphan, DeliveryOutcome.RetryScheduled, 1, "SNS01"),
            await failing.PublishNextAsync(retry, ct));
        await ScalarAsync(source, "UPDATE cotaflow.proposal_outbox SET available_at = now() WHERE event_id = @id", orphan, ct);
        Assert.Equal(new DeliveryResult(orphan, DeliveryOutcome.DeadLettered, 2, "SNS01"),
            await failing.PublishNextAsync(retry, ct));
        Assert.True((bool)(await ScalarAsync(source, """
            SELECT dead_at IS NOT NULL AND published_at IS NULL AND last_error = 'SNS01'
            FROM cotaflow.proposal_outbox WHERE event_id = @id
            """, orphan, ct))!);

        await AssertHostedWorkerAsync(source, db.ConnectionString, settings, ct);
    }

    private static async Task AssertHostedWorkerAsync(NpgsqlDataSource source, string connectionString,
        AwsProposalMessagingSettings settings, CancellationToken ct)
    {
        using var root = new WebApplicationFactory<Program>();
        using var api = root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Storage:Provider", "postgres");
            builder.UseSetting("ConnectionStrings:CotaFlow", connectionString);
            builder.UseSetting("Outbox:Enabled", "true");
            builder.UseSetting("Outbox:Transport", "sns-sqs");
            builder.UseSetting("Outbox:Aws:Region", settings.Region);
            builder.UseSetting("Outbox:Aws:ServiceUrl", settings.ServiceUrl);
            builder.UseSetting("Outbox:Aws:TopicArn", settings.TopicArn);
            builder.UseSetting("Outbox:Aws:QueueUrl", settings.QueueUrl);
            builder.UseSetting("Outbox:Aws:DeadLetterQueueArn", settings.DeadLetterQueueArn);
            builder.UseSetting("Outbox:Aws:WaitSeconds", "1");
            builder.ConfigureServices(services => services.PostConfigure<AuthSettings>(auth =>
            {
                auth.SigningKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                var hasher = AuthSettings.CreatePasswordHasher();
                auth.OperatorPasswordHash = hasher.HashPassword("operator", Guid.NewGuid().ToString());
                auth.ReviewerPasswordHash = hasher.HashPassword("reviewer", Guid.NewGuid().ToString());
                auth.AuditorPasswordHash = hasher.HashPassword("auditor", Guid.NewGuid().ToString());
            }));
        });
        using var client = api.CreateClient();
        using var ready = await client.GetAsync("/health/ready", ct);
        ready.EnsureSuccessStatusCode();
        var eventId = (await CreateProposalAsync(source, ct)).Change!.Id;
        for (var poll = 0; poll < 50; poll++)
        {
            if ((bool)(await ScalarAsync(source, """
                SELECT EXISTS (SELECT 1 FROM cotaflow.proposal_event_projection WHERE event_id = @id)
                    AND EXISTS (SELECT 1 FROM cotaflow.proposal_outbox WHERE event_id = @id AND published_at IS NOT NULL)
                    AND NOT EXISTS (SELECT 1 FROM cotaflow.proposal_event_queue WHERE event_id = @id)
                """, eventId, ct))!)
                return;
            await Task.Delay(200, ct);
        }
        throw new InvalidOperationException("O worker hospedado não concluiu a entrega pelo transporte SNS/SQS.");
    }

    private static async Task<DeliveryResult> ReceiveUntilDeliveryAsync(SqsProposalEventConsumer consumer,
        DeliveryRetryPolicy retry, CancellationToken ct)
    {
        for (var poll = 0; poll < 8; poll++)
            if (await consumer.ConsumeNextAsync(retry, ct) is { } result)
                return result;
        throw new InvalidOperationException("Mensagem de teste não recebida.");
    }

    private static async Task<Proposal> CreateProposalAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        var proposal = Proposal.Create("GRP-LAB", "CAND-MESSAGING", DateTimeOffset.UtcNow);
        var actor = new OperationActor("operator", ActorRole.Operator);
        var identity = CommandIdentity.Create(actor, Guid.NewGuid(), "create", "GRP-LAB", "CAND-MESSAGING");
        await new PostgresProposalRepository(source).CommitAsync(identity, null, proposal,
            ProposalAuditEntry.For(actor, null, proposal), ct);
        return proposal;
    }

    private static async Task<object?> ScalarAsync(NpgsqlDataSource source, string sql, Guid id, CancellationToken ct)
    {
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(ct);
    }
}
