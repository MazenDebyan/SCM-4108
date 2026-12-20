# Multi-stage Dockerfile for SCM-4108 Service B (Ticket Capacity - gRPC HTTP/2)
# Build from repository root:
#   docker build -f src/CapacityService/Dockerfile -t scm-4108-capacity-service:1.0.0 .

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project file and shared inputs first for layer caching
COPY src/CapacityService/CapacityService.csproj src/CapacityService/
COPY contracts/capacity.proto contracts/capacity.proto
COPY assignment-config.json assignment-config.json
RUN dotnet restore src/CapacityService/CapacityService.csproj

# Copy source and publish Release output
COPY src/CapacityService/ src/CapacityService/
RUN dotnet publish src/CapacityService/CapacityService.csproj \
    --configuration Release \
    --no-restore \
    -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    CAPACITY_GRPC_PORT=50051 \
    ASSIGNMENT_CONFIG_PATH=/app/assignment-config.json \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .

# Run as non-root user provided by official .NET 8 ASP.NET image
USER app

# 50051: Internal gRPC HTTP/2 (h2c) endpoint (do not expose publicly)
EXPOSE 50051

ENTRYPOINT ["dotnet", "Scm4108.CapacityService.dll"]
