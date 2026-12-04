// The project's own namespaces, kept here so every file's using list stays sorted whatever the project is named.
global using MyProject.Api.Common;
#if (UseDatabase)
global using MyProject.Api.Data;
#endif
#if (UseAuth)
global using MyProject.Api.Features.ApiKeys;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Approvals;
#endif
#if (UseDatabase)
global using MyProject.Api.Features.Audit;
#endif
#if (UseAuth)
global using MyProject.Api.Features.Auth;
#endif
#if (UseBilling)
global using MyProject.Api.Features.Billing;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Compliance;
#endif
#if (UseStorage)
global using MyProject.Api.Features.Files;
#endif
#if (UseAuth && UseJobs)
global using MyProject.Api.Features.Jobs;
#endif
global using MyProject.Api.Features.Notes;
#if (UseNotifications)
global using MyProject.Api.Features.Notifications;
#endif
#if (UseAuth)
global using MyProject.Api.Features.Profiles;
#endif
#if (UseRealtime)
global using MyProject.Api.Features.Realtime;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Tenancy;
#endif
#if (UseWebhooks)
global using MyProject.Api.Features.Webhooks;
#endif
global using MyProject.Api.Infrastructure;
#if (UseCache)
global using MyProject.Api.Infrastructure.Caching;
#endif
#if (UseDocuments)
global using MyProject.Api.Infrastructure.Documents;
#endif
#if (UseSmtp)
global using MyProject.Api.Infrastructure.Email;
#endif
#if (UseNotifications || UseWebhooks || UseBillingProvider)
global using MyProject.Api.Infrastructure.Http;
#endif
global using MyProject.Api.Infrastructure.Idempotency;
global using MyProject.Api.Infrastructure.Jobs;
#if (UseMessaging)
global using MyProject.Api.Infrastructure.Messaging;
#endif
#if (UseStorage)
global using MyProject.Api.Infrastructure.Storage;
#endif
global using MyProject.Api.Resources;
