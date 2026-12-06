# Run and stop SmartHospital from your own terminal

Everything below is typed in a terminal (PowerShell or the VS Code terminal) opened in the project folder:

```powershell
cd C:\Users\ACER\Documents\PROGRAMMING\hospital-management-system
```

## 1. What must be installed

| Needed | Check with | Expected |
|---|---|---|
| .NET 10 SDK | `dotnet --version` | `10.0.xxx` (built with 10.0.403) |
| SQL Server LocalDB | `sqllocaldb info` | lists `MSSQLLocalDB` |

LocalDB is the database. It installs with Visual Studio and runs as a small background process on demand, so
**Docker is not needed.** (An optional Docker route is at the end.)

## 2. First time only

```powershell
dotnet tool restore
```

This installs the EF Core command-line tool (`dotnet ef`) that is pinned in `dotnet-tools.json`. You only need it for
database commands such as reset. Packages for the app itself restore automatically on the first run.

## 3. Start the project

```powershell
dotnet run --project src/SmartHospital.Web --launch-profile http
```

What happens:

1. The project builds (first time: about a minute because packages download).
2. In Development the app creates the `SmartHospital` database in LocalDB, applies the migrations and, **only if the
   database is empty,** fills it with demo data. This takes about a minute the first time. Later starts take seconds.
3. When you see this line the site is ready:

   ```
   Now listening on: http://localhost:5102
   ```

4. Open **http://localhost:5102** in a browser. (The launch profile may open it for you.)

The terminal stays busy while the app runs. Leave it open. Log lines appear there; that is normal.

### HTTPS instead (optional)

```powershell
dotnet dev-certs https --trust      # once only, accept the prompt
dotnet run --project src/SmartHospital.Web --launch-profile https
```

Site: **https://localhost:7010**

### Sign in

All demo accounts use the password `Demo!Pass123`.

| Email | Role |
|---|---|
| `patient@demo.local` | Patient |
| `doctor@demo.local` | Doctor |
| `reception@demo.local` | Receptionist |
| `pharmacy@demo.local` | Pharmacist |
| `admin@demo.local` | Hospital admin |
| `platform@demo.local` | Platform admin |

Tip: use separate browser profiles or private windows to be signed in as several roles at once. A browser shares one
sign-in per profile.

## 4. Stop the project

**Normal way:** click the terminal where it is running and press **Ctrl + C**. Wait for the prompt to return.

**If the terminal was closed or the app is still holding the port** (for example "address already in use" on the next
start), find and stop whatever is listening on port 5102:

```powershell
Get-NetTCPConnection -LocalPort 5102 -State Listen | Select-Object OwningProcess
Stop-Process -Id <the number shown>
```

Command Prompt equivalent:

```
netstat -ano | findstr :5102
taskkill /PID <the number shown> /F
```

Check it is stopped: `Get-NetTCPConnection -LocalPort 5102 -State Listen` should print nothing.

Stopping the app does **not** delete data. The database stays in LocalDB.

### Stop the database as well (optional)

LocalDB shuts itself down when idle, so this is rarely needed. To do it by hand:

```powershell
sqllocaldb stop MSSQLLocalDB
```

It restarts automatically the next time the app connects.

## 5. Everyday commands

| Goal | Command |
|---|---|
| Build everything | `dotnet build SmartHospital.slnx` |
| Run all tests (79) | `dotnet test` |
| Run only unit tests | `dotnet test tests/SmartHospital.UnitTests` |
| Run only integration tests | `dotnet test tests/SmartHospital.IntegrationTests` |
| Start with live reload of code edits | `dotnet watch run --project src/SmartHospital.Web --launch-profile http` |

The integration tests make their own temporary databases (`SmartHospital_Test_<random>`) and delete them when
finished, so they never touch your demo data. You can run them while the app is stopped or running.

> **Build fails with "file is being used by another process"?** The app is still running and has the program files
> locked. Stop it (section 4), then build again.

## 6. Reset the demo data

Demo data is dated relative to the day it was created, so after a few days "today" looks stale. Reset:

```powershell
# 1. stop the app first
dotnet ef database drop -f -p src/SmartHospital.Infrastructure -s src/SmartHospital.Web
# 2. start it again; it recreates and reseeds the database
dotnet run --project src/SmartHospital.Web --launch-profile http
```

Anything you did in the app (bookings, approvals, ratings) is lost by a reset. That is the point.

## 7. Look inside the database (optional)

```powershell
sqlcmd -S "(localdb)\mssqllocaldb" -d SmartHospital -Q "select count(*) from Appointments"
```

In Visual Studio you can also use **View > SQL Server Object Explorer > (localdb)\MSSQLLocalDB**.

## 8. Turn on the written AI digest (optional)

Everything works without this. The **Write digest** button on the admin Insights page stays disabled until a key
exists. To enable it, without putting the key in any file:

```powershell
dotnet user-secrets set "Ai:Claude:ApiKey" "<your Anthropic API key>" --project src/SmartHospital.Web
```

Restart the app. Each digest is a paid API call and only totals and rates are sent. To remove the key:
`dotnet user-secrets remove "Ai:Claude:ApiKey" --project src/SmartHospital.Web`.

## 9. Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `Unable to find package` or restore errors | No internet on first run. Connect and rerun. |
| `dotnet ef` says command not found | Run `dotnet tool restore` once. |
| Cannot connect to `(localdb)\mssqllocaldb` | `sqllocaldb info` shows nothing: install LocalDB (Visual Studio installer, "SQL Server Express LocalDB"). |
| Port 5102 already in use | An old copy is running. Stop it (section 4). |
| Site says "Failed to determine the https port" in the log | Harmless when using the `http` profile. |
| Pages look empty or dates look old | Demo data is stale. Reset (section 6). |
| Browser shows a certificate warning on https | Run `dotnet dev-certs https --trust`. |
| First start seems frozen for a minute | It is seeding about 40,000 appointments. Wait for "Now listening". |

## 10. Optional: SQL Server in Docker instead of LocalDB

This is an alternative, **not used or tested in this project** (all verification here used LocalDB). Use it only if
LocalDB is unavailable, for example on Mac or Linux.

```powershell
docker run -d --name smarthospital-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD="Your_strong_Passw0rd" -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest

$env:ConnectionStrings__DefaultConnection = "Server=localhost,1433;Database=SmartHospital;User Id=sa;Password=Your_strong_Passw0rd;TrustServerCertificate=True"
dotnet run --project src/SmartHospital.Web --launch-profile http
```

The environment variable overrides the LocalDB connection string for that terminal window only. The app then creates
and seeds the database inside the container exactly as it does in LocalDB. To stop and remove it:

```powershell
docker stop smarthospital-sql
docker rm smarthospital-sql
```
