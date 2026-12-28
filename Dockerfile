# docker build --build-arg HOST=Nabard.Game.Host .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG HOST
WORKDIR /src
COPY . .
RUN dotnet publish src/$HOST -c Release -o /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG HOST
ENV HOST=$HOST
WORKDIR /app
COPY --from=build /app .
RUN mkdir /keys && chown $APP_UID /keys
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet $HOST.dll"]
