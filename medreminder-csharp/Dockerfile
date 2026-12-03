# Server MedReminder (API + website) untuk hosting dengan Docker.
#   docker build -t medreminder .
#   docker run -p 8080:8080 -e ConnectionStrings__MedReminder="Server=...;Database=medreminder;User ID=...;Password=..." -e Jwt__Secret="..." medreminder
# Atau jalankan bersama MySQL: docker compose up -d   (lihat docker-compose.yml)

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/MedReminder.Core/ src/MedReminder.Core/
COPY src/MedReminder.UI/ src/MedReminder.UI/
COPY src/MedReminder.Server/ src/MedReminder.Server/
RUN dotnet publish src/MedReminder.Server -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://0.0.0.0:8080 \
    TrustProxy=true \
    DataProtection__KeysPath=/data/keys
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "MedReminder.Server.dll"]
