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
COPY src/MyProject.Server/MyProject.Server.csproj src/MyProject.Server/
RUN dotnet restore src/MyProject.Server/MyProject.Server.csproj -a $TARGETARCH
COPY .editorconfig ./
COPY src/ src/
#if (UseWeb)
COPY --from=web /src/src/MyProject.Server/wwwroot src/MyProject.Server/wwwroot
#endif
RUN dotnet publish src/MyProject.Server/MyProject.Server.csproj -c Release -a $TARGETARCH --no-restore -o /app/publish -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
#if (UseUdp)
EXPOSE 5091/udp
#endif
COPY --from=build /app/publish .
#if (!UseWeb)
# The Development test page is not served in Production; leave it out of the image.
RUN rm -rf wwwroot
#endif
# Runs as the image's non-root "app" user.
USER $APP_UID
ENTRYPOINT ["dotnet", "MyProject.Server.dll"]
