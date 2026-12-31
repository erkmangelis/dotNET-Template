// The project's own namespaces, kept here so every file's using list stays sorted whatever the project is named.
#if (UseCompact)
global using MyProject.Api.Common;
#endif
#if (UseDatabase)
global using MyProject.Api.Data;
#endif
#if (UseAi)
global using MyProject.Api.Features.Ai;
#endif
#if (UseAuth)
global using MyProject.Api.Features.ApiKeys;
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
#if (UseMedia)
global using MyProject.Api.Features.Media;
#endif
#if (UseCompact && UseNotes)
#if (!UseDatabase || UseAuth)
global using MyProject.Api.Features.Notes;
#endif
#endif
#if (UseNotifications)
global using MyProject.Api.Features.Notifications;
#endif
#if (UseTimeseries)
global using MyProject.Api.Features.Readings;
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Tenancy;
#endif
#if (UseWebhooks)
global using MyProject.Api.Features.Webhooks;
#endif
global using MyProject.Api.Infrastructure;
#if (UseDocuments)
global using MyProject.Api.Infrastructure.Documents;
#endif
#if (UseSmtp)
global using MyProject.Api.Infrastructure.Email;
#endif
global using MyProject.Api.Infrastructure.Http;
global using MyProject.Api.Infrastructure.Jobs;
global using MyProject.Api.Resources;
