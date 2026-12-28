FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY . .
ARG SOURCE_REVISION_ID
RUN dotnet restore src/Adminbot.Host/Adminbot.Host.csproj -r linux-x64
RUN dotnet publish src/Adminbot.Host/Adminbot.Host.csproj -c Release -f net10.0 -r linux-x64 \
    --self-contained false --no-restore -p:SourceRevisionId="${SOURCE_REVISION_ID}" -o /release

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /release/ ./
# Supply private settings and both databases together at runtime. Never bake them into the image.
VOLUME ["/app/Data"]
ENTRYPOINT ["./Adminbot"]
