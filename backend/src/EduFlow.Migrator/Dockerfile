FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/EduFlow.Migrator/EduFlow.Migrator.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0.16
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "EduFlow.Migrator.dll"]
