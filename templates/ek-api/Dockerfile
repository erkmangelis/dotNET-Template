# syntax=docker/dockerfile:1
# Multi-arch build: docker buildx build --platform linux/amd64,linux/arm64 .
# The SDK stage runs on the build machine's own architecture and cross-publishes for the target.

# Base images are pinned by digest, so a build gets the same bytes until Dependabot proposes the
# next .NET 10 patch (it keeps the tag and moves the digest).
#if (UseWeb)
# The web app (web/) is built once, on the build machine's own architecture: its output is plain
# files, the same for every target. npm ci installs exactly what package-lock.json lists.
FROM --platform=$BUILDPLATFORM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

#endif
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/MyProject.Analyzers/MyProject.Analyzers.csproj src/MyProject.Analyzers/
COPY src/MyProject.Analyzers.CodeFixes/MyProject.Analyzers.CodeFixes.csproj src/MyProject.Analyzers.CodeFixes/
COPY src/MyProject.Api/MyProject.Api.csproj src/MyProject.Api/
#if (UseLayered)
COPY src/MyProject.Application/MyProject.Application.csproj src/MyProject.Application/
COPY src/MyProject.Domain/MyProject.Domain.csproj src/MyProject.Domain/
COPY src/MyProject.Infrastructure/MyProject.Infrastructure.csproj src/MyProject.Infrastructure/
#endif
#if (UseModular)
COPY src/MyProject.SharedKernel/MyProject.SharedKernel.csproj src/MyProject.SharedKernel/
COPY src/Modules/Notes/MyProject.Modules.Notes/MyProject.Modules.Notes.csproj src/Modules/Notes/MyProject.Modules.Notes/
#if (UseMessaging)
COPY src/Modules/Notes/MyProject.Modules.Notes.Contracts/MyProject.Modules.Notes.Contracts.csproj src/Modules/Notes/MyProject.Modules.Notes.Contracts/
#endif
#endif
#if (UseWorker)
COPY src/MyProject.Worker/MyProject.Worker.csproj src/MyProject.Worker/
# Restoring the worker restores the API it references.
RUN dotnet restore src/MyProject.Worker/MyProject.Worker.csproj -a $TARGETARCH
#else
RUN dotnet restore src/MyProject.Api/MyProject.Api.csproj -a $TARGETARCH
#endif
COPY .editorconfig ./
COPY src/ src/
#if (UseWeb)
COPY --from=web /src/src/MyProject.Api/wwwroot src/MyProject.Api/wwwroot
#endif
RUN dotnet publish src/MyProject.Api/MyProject.Api.csproj -c Release -a $TARGETARCH --no-restore -o /app/publish -p:UseAppHost=false

#if (UseDatabase)
# Migration bundle: a single executable that applies pending migrations, run before the API starts.
FROM build AS bundle
ARG TARGETARCH
COPY .config/dotnet-tools.json .config/
RUN dotnet tool restore
#if (UseModuleContexts)
# One bundle per context: the app's tables, then each feature's (see Data/ModuleDatabase.cs).
#endif
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context AppDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle
#if (UseNotifications)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context NotificationsDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-notifications
#endif
#if (UseWebhooks)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context WebhooksDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-webhooks
#endif
#if (UseBilling)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context BillingDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-billing
#endif
#if (UseSearch)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context SearchDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-search
#endif
#if (UseGeo)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context PlacesDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-places
#endif
#if (UseTimeseries)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context ReadingsDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-readings
#endif
#if (UseAi)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context AiDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-ai
#endif
#if (UseRag)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context RetrievalDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-retrieval
#endif
#if (UseMedia)
RUN RID="linux-$([ "$TARGETARCH" = "amd64" ] && echo x64 || echo "$TARGETARCH")" \
    && dotnet ef migrations bundle --project src/MyProject.Api --configuration Release --context MediaDbContext \
       --target-runtime "$RID" --self-contained --output /app/efbundle-media
#endif

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0@sha256:14ef568e29509363c849d0817d7cce71220d0c8b14d30911546320c956c09329 AS migrator
#if (UseModuleContexts)
COPY --from=bundle /app/efbundle* /app/
#else
COPY --from=bundle /app/efbundle /app/efbundle
#endif
#if (UseSqlite)
# The database file lives on the app-data volume; the volume takes this folder's owner.
RUN mkdir /data && chown $APP_UID /data
#endif
USER $APP_UID
#if (UseModuleContexts)
# The app's bundle first, then each feature's; the first that fails stops the rest.
ENTRYPOINT ["/bin/sh", "-c", "for bundle in /app/efbundle /app/efbundle-*; do \"$bundle\" || exit 1; done"]
#endif
#if (!UseModuleContexts)
ENTRYPOINT ["/app/efbundle"]
#endif

#endif
#if (UseWorker)
FROM build AS worker-build
ARG TARGETARCH
RUN dotnet publish src/MyProject.Worker/MyProject.Worker.csproj -c Release -a $TARGETARCH --no-restore -o /app/worker -p:UseAppHost=false

# The worker image: runs the jobs the API queues. Build it with --target worker.
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS worker
#if (UseMedia)
# ffmpeg from the distribution's packages (Ubuntu, which the .NET images are built on): security
# updates come with the image, and it includes x264. That build is GPL: running it on your own
# servers asks nothing of you; shipping this image to others does. See docs/media.md.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
#endif
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
COPY --from=worker-build /app/worker .
#if (UseSqlite)
RUN mkdir /data && chown $APP_UID /data
#endif
USER $APP_UID
ENTRYPOINT ["dotnet", "MyProject.Worker.dll"]

#endif
FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS final
#if (UseMedia && !UseWorker)
# Conversions run in the API (no worker), so this image has ffmpeg, from the distribution's packages
# (Ubuntu, which the .NET images are built on): security updates come with the image, and it includes
# x264. That build is GPL: running it on your own servers asks nothing of you; shipping this image to
# others does. See docs/media.md.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
#endif
WORKDIR /app
#if (UseGrpc)
# 8080 for HTTP/1.1 and 8081 for gRPC (HTTP/2 without TLS); see docs/grpc.md.
ENV ASPNETCORE_HTTP_PORTS=8080;8081
EXPOSE 8080 8081
#else
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
#endif
COPY --from=build /app/publish .
#if (UseSqlite)
RUN mkdir /data && chown $APP_UID /data
#endif
# Runs as the image's non-root "app" user.
USER $APP_UID
ENTRYPOINT ["dotnet", "MyProject.Api.dll"]
