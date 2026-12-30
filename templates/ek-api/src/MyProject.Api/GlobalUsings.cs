// The project's own namespaces, kept here so every file's using list stays sorted whatever the project is named.
#if (UseNotes || UseDatabase)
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
#endif
#if (UseTenancy)
global using MyProject.Api.Features.Approvals;
#endif
#if (UseDatabase)
#if (UseNotes || UseAuth)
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
#if (UseGraphql)
global using MyProject.Api.Features.GraphQL;
#endif
#if (UseGrpc)
global using MyProject.Api.Features.Grpc;
#endif
#if (UseAuth && UseJobs)
global using MyProject.Api.Features.Jobs;
#endif
#if (UseMedia)
global using MyProject.Api.Features.Media;
#endif
#if (UseNotes)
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
#if (UseCache)
global using MyProject.Api.Infrastructure.Caching;
#endif
#if (UseDocuments)
global using MyProject.Api.Infrastructure.Documents;
#endif
#if (UseSmtp)
global using MyProject.Api.Infrastructure.Email;
#endif
#if (UseIdentity || UseNotifications || UseWebhooks || UseBillingProvider || UseMeilisearch || UseAi)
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
