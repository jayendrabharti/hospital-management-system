#!/bin/bash
# Starts PostgreSQL inside the container, creates the database, then runs the app.
# On start the app applies migrations and (Seed__Demo=true) fills an empty database with demo data.
# Without a persistent disk the database is empty on every start, so the demo data is rebuilt each time.
set -euo pipefail

PGBIN="$(ls -d /usr/lib/postgresql/*/bin | sort -V | tail -1)"
export PGDATA="${PGDATA:-/var/lib/postgresql/data}"
DB_NAME="${DB_NAME:-smarthospital}"

if [ ! -s "$PGDATA/PG_VERSION" ]; then
  echo "[entrypoint] creating a new PostgreSQL cluster in $PGDATA"
  # Loopback-only server, so trust auth is enough; nothing outside the container can connect.
  "$PGBIN/initdb" -D "$PGDATA" -U postgres --auth=trust --encoding=UTF8 --locale=C.UTF-8 >/dev/null
fi

echo "[entrypoint] starting PostgreSQL"
"$PGBIN/postgres" -D "$PGDATA" \
  -c listen_addresses=127.0.0.1 -c port=5432 -c unix_socket_directories=/tmp \
  -c max_connections=60 -c shared_buffers=64MB -c work_mem=4MB -c fsync=on &
PG_PID=$!

for _ in $(seq 1 60); do
  "$PGBIN/pg_isready" -h 127.0.0.1 -p 5432 -q && break
  kill -0 "$PG_PID" 2>/dev/null || { echo "[entrypoint] PostgreSQL exited during start-up"; exit 1; }
  sleep 1
done
"$PGBIN/pg_isready" -h 127.0.0.1 -p 5432 -q || { echo "[entrypoint] PostgreSQL did not become ready"; exit 1; }

if ! "$PGBIN/psql" -h 127.0.0.1 -U postgres -tAc "SELECT 1 FROM pg_database WHERE datname='$DB_NAME'" | grep -q 1; then
  echo "[entrypoint] creating database $DB_NAME"
  "$PGBIN/createdb" -h 127.0.0.1 -U postgres "$DB_NAME"
fi

# Render supplies PORT; default to the port the Dockerfile exposes.
export ASPNETCORE_URLS="http://0.0.0.0:${PORT:-10000}"

echo "[entrypoint] starting the app on $ASPNETCORE_URLS"
cd /app
dotnet SmartHospital.Web.dll &
APP_PID=$!

stop_all() {
  kill -TERM "$APP_PID" 2>/dev/null || true
  wait "$APP_PID" 2>/dev/null || true
  # SIGINT is PostgreSQL's "fast shutdown".
  kill -INT "$PG_PID" 2>/dev/null || true
  wait "$PG_PID" 2>/dev/null || true
}
trap 'stop_all; exit 0' TERM INT

# If either process dies, stop the other and exit so Render restarts the service.
set +e
wait -n "$APP_PID" "$PG_PID"
code=$?
echo "[entrypoint] a process exited with code $code; shutting down"
stop_all
exit "$code"
