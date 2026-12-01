FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Chat.Contracts/Chat.Contracts.csproj src/Chat.Contracts/
COPY src/Chat.Core/Chat.Core.csproj src/Chat.Core/
COPY src/Chat.Infrastructure/Chat.Infrastructure.csproj src/Chat.Infrastructure/
COPY src/Chat.Api/Chat.Api.csproj src/Chat.Api/
RUN dotnet restore src/Chat.Api/Chat.Api.csproj

COPY src/ src/
RUN dotnet publish src/Chat.Api/Chat.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Chat.Api.dll"]