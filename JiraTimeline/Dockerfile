FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS base
USER root
ARG POSTGRESQL_MAJOR=18
# Публичный ключ PGDG закреплён по контрольной сумме.
ADD --checksum=sha256:0144068502a1eddd2a0280ede10ef607d1ec592ce819940991203941564e8e76 --chmod=0644 https://www.postgresql.org/media/keys/ACCC4CF8.asc /usr/share/keyrings/postgresql.asc
RUN printf 'Types: deb\nURIs: https://apt.postgresql.org/pub/repos/apt\nSuites: noble-pgdg\nComponents: main\nSigned-By: /usr/share/keyrings/postgresql.asc\n' > /etc/apt/sources.list.d/pgdg.sources \
    && apt-get update -o APT::Update::Error-Mode=any \
    && apt-get install -y --no-install-recommends "postgresql-client-$POSTGRESQL_MAJOR" fonts-dejavu-core \
    && "/usr/lib/postgresql/$POSTGRESQL_MAJOR/bin/pg_dump" --version \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

# Компиляторы .NET и TypeScript работают на архитектуре сборочной машины.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
ARG TARGETARCH
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY global.json ./
COPY libs/ libs/
COPY JiraTimeline.Domain/JiraTimeline.Domain.csproj JiraTimeline.Domain/
COPY JiraTimeline.Application/JiraTimeline.Application.csproj JiraTimeline.Application/
COPY JiraTimeline.Infrastructure/JiraTimeline.Infrastructure.csproj JiraTimeline.Infrastructure/
COPY JiraTimeline/JiraTimeline.csproj JiraTimeline/
RUN dotnet restore JiraTimeline/JiraTimeline.csproj -a "$TARGETARCH"
COPY JiraTimeline.Domain/ JiraTimeline.Domain/
COPY JiraTimeline.Application/ JiraTimeline.Application/
COPY JiraTimeline.Infrastructure/ JiraTimeline.Infrastructure/
COPY JiraTimeline/ JiraTimeline/
RUN dotnet publish JiraTimeline/JiraTimeline.csproj -c "$BUILD_CONFIGURATION" -a "$TARGETARCH" \
    --no-restore --no-self-contained -p:UseAppHost=false -o /publish \
    && test -s /publish/wwwroot/dist/pages/index.js \
    && test -s /publish/wwwroot/dist/pages/updates.js \
    && test -s /publish/wwwroot/lib/signalr/signalr.min.js \
    && test -s /publish/wwwroot/lib/signalr/LICENSE.txt \
    && test -s /publish/wwwroot/dist/pages/login.js \
    && test -s /publish/wwwroot/lib/bootstrap/bootstrap.min.css \
    && test ! -e /publish/Config/config.json

FROM base AS final
LABEL org.opencontainers.image.title="JiraTimeline" \
      org.opencontainers.image.description="Отчёты по задачам и списаниям времени в Jira Cloud"
COPY --from=build /publish/ ./
ENTRYPOINT ["dotnet", "JiraTimeline.dll"]
