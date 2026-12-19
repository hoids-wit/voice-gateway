# syntax=docker/dockerfile:1

# ---------------------------------------------------------------------------
# Build stage
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so Docker layer caching survives source-only changes.
COPY src/VoiceGateway/VoiceGateway.csproj src/VoiceGateway/
RUN dotnet restore src/VoiceGateway/VoiceGateway.csproj

COPY src/VoiceGateway/ src/VoiceGateway/
RUN dotnet publish src/VoiceGateway/VoiceGateway.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

# ---------------------------------------------------------------------------
# Runtime stage
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

# Kestrel listens on http://+:8080 (see appsettings.json).
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080

ENTRYPOINT ["dotnet", "VoiceGateway.dll"]
