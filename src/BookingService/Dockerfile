# Multi-stage Dockerfile for SCM-4108 Service A (Booking Management)
# Build from repository root:
#   docker build -f src/BookingService/Dockerfile -t scm-4108-booking-service:1.0.0 .

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project file and shared inputs first for layer caching
COPY src/BookingService/BookingService.csproj src/BookingService/
COPY contracts/capacity.proto contracts/capacity.proto
COPY assignment-config.json assignment-config.json
RUN dotnet restore src/BookingService/BookingService.csproj

# Copy source and publish Release output
COPY src/BookingService/ src/BookingService/
RUN dotnet publish src/BookingService/BookingService.csproj \
    --configuration Release \
    --no-restore \
    -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    BOOKING_HTTP_PORT=8080 \
    BOOKING_SOAP_PORT=8081 \
    ASSIGNMENT_CONFIG_PATH=/app/assignment-config.json \
    DOTNET_EnableDiagnostics=0

COPY --from=build /app/publish .

# Run as non-root user provided by official .NET 8 ASP.NET image
USER app

# 8080: REST + Swagger + WebSocket + /health
# 8081: Internal SOAP 1.1 endpoint (do not expose publicly)
EXPOSE 8080 8081

ENTRYPOINT ["dotnet", "Scm4108.BookingService.dll"]
