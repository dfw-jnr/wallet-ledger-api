# Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY WalletLedger.slnx ./
COPY src/WalletLedger.Domain/WalletLedger.Domain.csproj src/WalletLedger.Domain/
COPY src/WalletLedger.Api/WalletLedger.Api.csproj src/WalletLedger.Api/
RUN dotnet restore src/WalletLedger.Api/WalletLedger.Api.csproj
COPY src/ src/
RUN dotnet publish src/WalletLedger.Api/WalletLedger.Api.csproj -c Release -o /app --no-restore

# Run as the non-root user that the ASP.NET image provides
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "WalletLedger.Api.dll"]
