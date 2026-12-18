FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY src/FuRIA.Shared/FuRIA.Shared.csproj src/FuRIA.Shared/
COPY src/FuRIA.Server/FuRIA.Server.csproj src/FuRIA.Server/
RUN dotnet restore src/FuRIA.Server/FuRIA.Server.csproj

COPY src/FuRIA.Shared/ src/FuRIA.Shared/
COPY src/FuRIA.Server/ src/FuRIA.Server/
RUN dotnet publish src/FuRIA.Server/FuRIA.Server.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_ENVIRONMENT=Production
ENV PORT=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "FuRIA.Server.dll"]
