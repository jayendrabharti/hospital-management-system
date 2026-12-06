# SmartHospital

A hospital operations platform built on .NET 10 and Blazor. It is not a full hospital management system and holds no
clinical records. It does three jobs:

1. **One network of hospitals.** Hospitals register, doctors work at several of them, and patients compare doctors and
   hospitals by open times, ratings and typical waiting before booking.
2. **Appointments that stay consistent.** Slots are computed from schedules, double booking is impossible, and every
   screen updates live.
3. **Medicine and ointment stock tied to demand.** Bookings feed an expected-need figure per department; shortfalls
   raise alerts and *suggested* allocations that a pharmacist approves.

AI supports staff and never decides: forecasts, ranked slot suggestions, stock alerts, an insights dashboard and an
optional written weekly digest. Clinical, prescribing and allocation decisions stay with people.

The design follows `Smart_Hospital_Doctor_Scheduling_AI_Project.pptx.pdf`. See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
for how it is built and where it differs from the first plan.

## Documents

| Document | Read it for |
|---|---|
| [docs/RUN-AND-STOP.md](docs/RUN-AND-STOP.md) | Starting, stopping, resetting and troubleshooting from your own terminal |
| [docs/DOCUMENTATION.md](docs/DOCUMENTATION.md) | What the project does: roles, workflows, pages, rules, AI features, configuration |
| [docs/DEMO-DATA.md](docs/DEMO-DATA.md) | Exactly what the demo data contains and the scenarios planted in it |
| [docs/VIVA-GUIDE.md](docs/VIVA-GUIDE.md) | Every technology and concept used, how a request flows, and model answers to likely viva questions |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | How the layers fit together and where it differs from the first plan |

## Run it

You need the .NET 10 SDK and SQL Server LocalDB (it ships with Visual Studio; `sqllocaldb info` should list `MSSQLLocalDB`).

```powershell
dotnet tool restore
dotnet run --project src/SmartHospital.Web --launch-profile http
```

Then open <http://localhost:5102>. The first start in Development creates the `SmartHospital` database, applies the
migrations and fills it with demo data, which takes about a minute. Later starts are immediate.

For HTTPS use `--launch-profile https` (<https://localhost:7010>) and run `dotnet dev-certs https --trust` once.

### Demo accounts

Development only. All use the password `Demo!Pass123`.

| Sign in as | Role | Start here |
|---|---|---|
| `patient@demo.local` | Patient | Search, book, rate a visit |
| `doctor@demo.local` | Doctor at two hospitals | Today's queue, availability and leave |
| `reception@demo.local` | Receptionist, Riverside General | Today's board, book for a patient |
| `pharmacy@demo.local` | Pharmacist, Riverside General | Allocation requests, alerts, forecast |
| `admin@demo.local` | Hospital admin, Riverside General | Insights, doctors, stock levels, audit trail |
| `platform@demo.local` | Platform admin | Approve the pending hospital, item catalogue |

### A five-minute demo

1. As the patient, open **Compare**, then book a doctor. The suggested times each say why they were suggested.
2. In another browser, signed in as reception, watch **Today's board** change without reloading.
3. As the pharmacist, open **Allocation requests**. Dermatology's ointments are short and the system has drafted a
   quantity. Approve it and watch stock move.
4. As the doctor, complete a visit and log the ointment used, then add leave. The preview lists affected patients.
5. As the admin, open **Insights** and the **audit trail** (it records who accepted or overrode each suggestion).

### Reset the demo data

Demo data is dated relative to the day it was created, so after a few days "today" looks stale. To start fresh:

```powershell
dotnet ef database drop -f -p src/SmartHospital.Infrastructure -s src/SmartHospital.Web
```

and start the app again.

## Tests

```powershell
dotnet test
```

* **Unit tests (54):** the slot engine (leave, capacity, time zones, daylight saving), appointment and stock rules,
  alert rules, forecasting, spike detection, slot ranking, a privacy check on what is sent to the language model, the
  Claude request and error handling against a local stand-in, and Blazor component tests.
* **Integration tests (25):** run the real application against a throwaway LocalDB database. They include ten patients
  booking one slot at the same moment, concurrent stock transfers, hospital-to-hospital access isolation, a visit from
  check-in to rating, and the stock-shortfall-to-approval flow.

## Configuration

| Setting | Purpose |
|---|---|
| `ConnectionStrings:DefaultConnection` | SQL Server connection. Defaults to LocalDB. |
| `Database:MigrateOnStartup` | Apply migrations at start. On in Development only. |
| `Seed:Demo` | Create demo data into an empty database. On in Development only. |
| `Bootstrap:PlatformAdminEmail` / `PlatformAdminPassword` | Creates the first platform administrator when none exists. Use this in production. |
| `Jobs:Forecasting` | Run the daily forecast job. On by default. |
| `Display:CurrencySymbol` | Shown before fees. Defaults to `$`. |
| `Ai:Recommendation:*` | Weights for suggested slots (soonness, time of day, ratings, expected load, punctuality). |
| `Ai:Claude:ApiKey` or `ANTHROPIC_API_KEY` | Turns on the written weekly digest. Without a key the dashboards work and the digest button is disabled. |

To enable the digest without putting a key in a file:

```powershell
dotnet user-secrets set "Ai:Claude:ApiKey" "<your key>" --project src/SmartHospital.Web
```

The digest receives only totals and rates. Hospital and doctor names and every patient detail are left out.

## Layout

```
src/
  SmartHospital.Domain          entities and pure rules: slot engine, stock maths, alert rules
  SmartHospital.Application     use-case services, validation, access checks, interfaces
  SmartHospital.Infrastructure  EF Core (SQL Server), Identity, live-update bus, daily job, demo seeder
  SmartHospital.AI              ML.NET forecasting, spike detection, slot ranking, insights, Claude digest
  SmartHospital.Web             Blazor app: pages, components, Identity pages
tests/
  SmartHospital.UnitTests
  SmartHospital.IntegrationTests
```

## Before using it with real patients

This is a working application, not yet a hardened one.

* **Email confirmation is off and no mail provider is connected.** Messages are written to the log. Anyone can create a
  patient account with any address, and a hospital admin adding an existing address as a doctor or staff member grants
  that account the role. Turn on `RequireConfirmedAccount` and connect a real sender first.
* **Live updates use an in-process bus,** so run a single server instance. Scaling out needs a SignalR backplane.
* **The Claude digest has been tested against a local stand-in for the API, not the live service,** because no key was
  available during development. Try it once with your key and read the output.
* Demo passwords and the demo seeder must never run outside Development.

Not built from the original wish list: waitlist auto-fill on cancellation, 24-hour reminders, cross-hospital transfer
suggestions for near-expiry stock, a learned ranking model, and a Dockerfile.
