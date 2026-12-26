# syntax=docker/dockerfile:1
# Multi-arch build: docker buildx build --platform linux/amd64,linux/arm64 .
# The SDK stage runs on the build machine's own architecture and cross-publishes for the target.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/MyProject.Analyzers/MyProject.Analyzers.csproj src/MyProject.Analyzers/
COPY src/MyProject.Analyzers.CodeFixes/MyProject.Analyzers.CodeFixes.csproj src/MyProject.Analyzers.CodeFixes/
COPY src/MyProject.Server/MyProject.Server.csproj src/MyProject.Server/
RUN dotnet restore src/MyProject.Server/MyProject.Server.csproj -a $TARGETARCH
COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/MyProject.Server/MyProject.Server.csproj -c Release -a $TARGETARCH --no-restore -o /app/publish -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
#if (UseUdp)
EXPOSE 5091/udp
#endif
COPY --from=build /app/publish .
# The Development test page is not served in Production; leave it out of the image.
RUN rm -rf wwwroot
# Runs as the image's non-root "app" user.
USER $APP_UID
ENTRYPOINT ["dotnet", "MyProject.Server.dll"]
