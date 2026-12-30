// The project's own namespaces, kept here so every file's using list stays sorted whatever the project is named.
#if (UseCompact)
#if (UseNotes || UseIdentity || UseTenancy || UseNotifications || UseStorage || UseRealtime || UseWebhooks || UseJobs)
global using MyProject.Api.Common;
#endif
#endif
#if (UseDatabase)
#if (UseNotes || UseAuth || UseJobs || UseStorage || UseWebhooks)
global using MyProject.Api.Data;
#endif
#endif
#if (UseAi)
global using MyProject.Api.Features.Ai;
#endif
#if (UseAuth)
global using MyProject.Api.Features.ApiKeys;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Approvals;
#endif
#if (UseDatabase)
#if (UseNotes || UseTenancy)
global using MyProject.Api.Features.Audit;
#endif
#endif
#if (UseAuth)
global using MyProject.Api.Features.Auth;
#endif
#if (UseBilling)
global using MyProject.Api.Features.Billing;
#endif
#if (UseMarten)
global using MyProject.Api.Features.Checklists;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Compliance;
#endif
#if (UseStorage)
global using MyProject.Api.Features.Files;
#endif
#if (UseMedia)
global using MyProject.Api.Features.Media;
#endif
#if (UseCompact && UseNotes)
global using MyProject.Api.Features.Notes;
#endif
#if (UseNotifications)
global using MyProject.Api.Features.Notifications;
#endif
#if (UseGeo)
global using MyProject.Api.Features.Places;
#endif
#if (UseAuth)
global using MyProject.Api.Features.Profiles;
#endif
#if (UseTimeseries)
global using MyProject.Api.Features.Readings;
#endif
#if (UseRealtime)
global using MyProject.Api.Features.Realtime;
#endif
#if (UseSearch)
global using MyProject.Api.Features.Search;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Tenancy;
#endif
#if (UseWebhooks)
global using MyProject.Api.Features.Webhooks;
#endif
global using MyProject.Api.Infrastructure;
#if (UseSmtp)
global using MyProject.Api.Infrastructure.Email;
#endif
#if (UseNotes)
global using MyProject.Api.Infrastructure.Idempotency;
#endif
#if (UseJobs)
global using MyProject.Api.Infrastructure.Jobs;
#endif
#if (UseStorage)
global using MyProject.Api.Infrastructure.Storage;
#endif
#if (UseAi)
global using MyProject.Api.IntegrationTests.Ai;
#endif
#if (UseBilling)
global using MyProject.Api.IntegrationTests.Billing;
#endif
#if (UseStorage)
#if (UseTenancy || UseMedia)
global using MyProject.Api.IntegrationTests.Files;
#endif
#endif
#if (UseMessaging)
global using MyProject.Api.IntegrationTests.Messaging;
#endif
#if (UseTenancy)
#if (UseNotes || UseIdentity || UseStorage || UseBilling || UseGeo || UseTimeseries || UseMarten || UseSearch || UseAi)
global using MyProject.Api.IntegrationTests.Tenancy;
#endif
#endif
#if (UseWebhooks)
global using MyProject.Api.IntegrationTests.Webhooks;
#endif
