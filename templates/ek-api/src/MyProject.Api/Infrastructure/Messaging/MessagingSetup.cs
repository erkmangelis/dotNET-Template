using Wolverine;
using Wolverine.EntityFrameworkCore;
#if (UsePostgres)
using Wolverine.Postgresql;
#endif
using Wolverine.RabbitMQ;
#if (UseSqlServer)
using Wolverine.SqlServer;
#elif (UseSqlite)
using Wolverine.Sqlite;
#endif

namespace MyProject.Api.Infrastructure.Messaging;

internal static class MessagingSetup
{
    /// <summary>
    /// Wolverine over RabbitMQ. Integration events go out through a transactional outbox: they are
    /// saved in the same transaction as the change they describe, and sent after it commits, so an
    /// event is never lost and never sent for a change that rolled back. Incoming messages pass an
    /// inbox in the database that drops duplicates, and scheduled messages and saga state are kept
    /// there too, so all of it survives restarts of the app and of the broker.
    /// </summary>
    /// <param name="builder">The host's builder.</param>
    /// <param name="listen">
    /// False in the worker: it sends through the same outbox (so a job's events are as safe as a
    /// request's) but listens to nothing and runs no handlers; the API handles what it sends.
    /// </param>
    public static WebApplicationBuilder AddMessaging(this WebApplicationBuilder builder, bool listen = true)
    {
        builder.Services.AddOptions<MessagingOptions>()
            .BindConfiguration(MessagingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        var autoProvision = builder.Configuration.GetValue($"{MessagingOptions.SectionName}:{nameof(MessagingOptions.AutoProvision)}", true);

        builder.Host.UseWolverine(options =>
        {
            // Handlers and sagas are found in this assembly, also when tests host the app.
            options.ApplicationAssembly = typeof(MessagingSetup).Assembly;
            if (!listen)
            {
                // A sender only: no handler or saga runs here, so none is looked for. Serverless runs
                // no durability agents, so this process never takes over the API's waiting messages
                // (it has no handlers for them); what it could not send at once, the API sends later.
                options.Discovery.DisableConventionalDiscovery();
                options.Durability.Mode = DurabilityMode.Serverless;
            }

            // One handler per message type. Wolverine 6 quietly combines two handlers of a message
            // into one chain, and a saga takes the messages it handles alone: a second, plain handler
            // of a saga's message is never called. Fail at startup instead of losing work.
            options.AssertNoCombinedHandlers();

            // The outbox, the inbox and scheduled messages, in the app's database. Wolverine creates
            // and updates its own tables at startup; they are left out of the EF Core migrations.
#if (UsePostgres)
            options.PersistMessagesWithPostgresqlUsingNamedConnection("Default", MessagingOptions.Schema);
#elif (UseSqlServer)
            options.PersistMessagesWithSqlServerUsingNamedConnection("Default", MessagingOptions.Schema);
#elif (UseSqlite)
            options.PersistMessagesWithSqliteUsingNamedConnection("Default");
#endif
            options.UseEntityFrameworkCoreTransactions();

            var rabbit = options.UseRabbitMqUsingNamedConnection(MessagingOptions.ConnectionName);
            if (autoProvision)
            {
                rabbit.AutoProvision();
            }

            // Integration events: what other services may react to. They go to a fanout exchange, and
            // this service's own queue is bound to it like any other subscriber's.
            options.PublishMessage<NoteCreated>().ToRabbitExchange(MessagingOptions.Exchange);
            options.PublishMessage<NoteUpdated>().ToRabbitExchange(MessagingOptions.Exchange);
            options.PublishMessage<NoteDeleted>().ToRabbitExchange(MessagingOptions.Exchange);
#if (UseAppEvents)
            if (listen)
            {
                // The app's own events (AppEvents through the outbox) stay in this process, on a durable
                // local queue, one at a time so a note's deletion never overtakes its creation.
                options.LocalQueueFor<AppEventMessage>().Sequential();
            }
            else
            {
                // From the worker they go to the API's queue, whose handler hands them to its listeners
                // (real-time clients, webhooks) that the worker does not have.
                options.PublishMessage<AppEventMessage>().ToRabbitQueue(MessagingOptions.Queue);
            }

#endif
            if (listen)
            {
                // One message at a time, in the order they arrived: a note's NoteUpdated is never handled
                // before its NoteCreated, which the follow-up saga relies on. Raise it for throughput only
                // with handlers that do not care about order.
                options.ListenToRabbitQueue(MessagingOptions.Queue, queue => queue.BindExchange(MessagingOptions.Exchange))
                    .Sequential();
            }

            options.Policies.UseDurableOutboxOnAllSendingEndpoints();
            options.Policies.UseDurableInboxOnAllListeners();
            // Durable local queues keep a local message in the database until it is handled, so an
            // event published with a change survives the app stopping before its handler ran.
            options.Policies.UseDurableLocalQueues();

            // Handler code is generated and compiled at startup (WolverineFx.RuntimeCompilation).
            // For faster cold starts, generate it ahead of time; see docs/messaging.md.
        });

        return builder;
    }
}
