FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

RUN dotnet tool install --global dotnet-ef --version 10.0.*
ENV PATH="$PATH:/root/.dotnet/tools"

COPY backend/Directory.Build.props backend/
COPY backend/src/Worker/Worker.csproj backend/src/Worker/
COPY backend/src/Contracts/Contracts.csproj backend/src/Contracts/

RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet restore backend/src/Worker/Worker.csproj -r linux-x64

COPY backend/ ./backend/

RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet ef migrations bundle \
    --project backend/src/Worker/Worker.csproj \
    --startup-project backend/src/Worker/Worker.csproj \
    --output /app/efbundle \
    -r linux-x64

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app

COPY --from=build /app/efbundle .
RUN chmod +x ./efbundle

ENTRYPOINT ["./efbundle"]