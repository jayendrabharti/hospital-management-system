# One image, two processes: PostgreSQL and the Blazor app. docker/entrypoint.sh starts both.
# Built for Render, but runs anywhere:  docker build -t smart-hospital . && docker run -p 8080:10000 smart-hospital

# ---- build ----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/ src/
RUN dotnet publish src/SmartHospital.Web/SmartHospital.Web.csproj -c Release -o /app /p:UseAppHost=false

# ---- runtime: ASP.NET + PostgreSQL ------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends postgresql postgresql-client tzdata libomp5 \
    && rm -rf /var/lib/apt/lists/* \
    # ML.NET's bundled MKL (used by the SSA forecaster) wants Intel's libiomp5; LLVM's libomp is a drop-in.
    && omp="$(ls /usr/lib/*/libomp.so.5)" && ln -s "$omp" "$(dirname "$omp")/libiomp5.so"

WORKDIR /app
COPY --from=build /app .
COPY docker/entrypoint.sh /entrypoint.sh
# Guard against CRLF line endings from a Windows checkout.
RUN sed -i 's/\r$//' /entrypoint.sh && chmod +x /entrypoint.sh \
    && mkdir -p /var/lib/postgresql/data \
    && chown -R postgres:postgres /app /var/lib/postgresql

# PostgreSQL refuses to run as root, so everything runs as the postgres user.
USER postgres

ENV ASPNETCORE_ENVIRONMENT=Production \
    # Render terminates TLS in front of the container; trust its X-Forwarded-* headers.
    ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
    PGDATA=/var/lib/postgresql/data \
    # The database listens on loopback only, so it is not reachable from outside the container.
    ConnectionStrings__DefaultConnection="Host=127.0.0.1;Port=5432;Database=smarthospital;Username=postgres" \
    Database__MigrateOnStartup=true \
    Seed__Demo=true \
    Jobs__Forecasting=true \
    Jobs__Reminders=true

EXPOSE 10000
ENTRYPOINT ["/entrypoint.sh"]
