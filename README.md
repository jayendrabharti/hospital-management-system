# SmartHospital

A hospital operations platform built on .NET 10 and Blazor. It is not a full hospital management system and holds no
clinical records. It does three jobs:

1. **One network of hospitals.** Hospitals register, doctors work at several of them, and patients compare doctors and
   hospitals by open times, ratings and typical waiting before booking.
2. **Appointments that stay consistent, with less waiting.** Slots are computed from schedules, double booking is
   impossible, and every screen updates live. Patients get a reminder a day ahead, can join a waitlist that is offered
   cancelled places, and on the day see how many people are ahead of them and roughly when they will be seen.
3. **Medicine and ointment stock tied to demand.** Bookings feed an expected-need figure per department; shortfalls
   raise alerts and *suggested* allocations that a pharmacist approves, and stock about to expire in one department is
   suggested for another that needs it.

AI supports staff and never decides: forecasts, ranked slot suggestions, stock alerts, rebalancing suggestions, an
insights dashboard that names scheduling and stock bottlenecks, and an optional written weekly digest. Clinical,
prescribing and allocation decisions stay with people.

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

You need the .NET 10 SDK and a PostgreSQL server on `localhost:5432` (user and password `postgres`). The quickest way is Docker:

```powershell
docker run -d --name smarthospital-pg -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:17
```

Any other PostgreSQL works too; point `ConnectionStrings__DefaultConnection` at it.

```powershell
dotnet tool restore
dotnet run --project src/SmartHospital.Web --launch-profile http
```

Then open <http://localhost:5102>. The first start in Development applies the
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

1. As the patient, open **Compare**, then book a doctor. The suggested times each say why they were suggested. Under
   them, **No time that suits you?** joins the doctor's waitlist.
2. In another browser, signed in as reception, watch **Today's board** change without reloading. Open the **Waitlist**
   panel: three patients are waiting for Dr. Sam Carter. Cancel one of his visits this week and the waiting patients
   are offered free times in their dates ("Last offered" fills in).
3. As the pharmacist, open **Allocation requests**. Dermatology's ointments are short and the system has drafted a
   quantity. Approve it and watch stock move. Below, **Even out stock between departments** suggests moving General
   Medicine's soon-to-expire Mupirocin to Dermatology.
4. As the doctor, start a visit from **Today's queue**. As the patient, **My appointments** shows the queue estimate
   for today's visits. Then complete the visit, log the ointment used, and add leave; the preview lists affected patients.
5. As the admin, open **Insights**: **Bottlenecks to watch** is at the top. Then the **audit trail** (it records who
   accepted or overrode each suggestion).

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

* **Unit tests (68):** the slot engine (leave, capacity, time zones, daylight saving), appointment and stock rules,
  alert rules, forecasting, spike detection, slot ranking, queue estimates, stock rebalancing, bottleneck rules, a
  privacy check on what is sent to the language model, the Claude request and error handling against a local stand-in,
  and Blazor component tests.
* **Integration tests (30):** run the real application against a throwaway PostgreSQL database (server from `TEST_DB_CONNECTION`, default
  `postgres`/`postgres` on `localhost:5432`). They include ten patients
  booking one slot at the same moment, concurrent stock transfers, hospital-to-hospital access isolation, a visit from
  check-in to rating, the stock-shortfall-to-approval flow, reminders, waitlist offers, the queue estimate, rebalancing
  and time zones west of UTC.

## Deploy on Render

The repo ships a `Dockerfile` that runs **PostgreSQL and the app in the same container**, and a `render.yaml` blueprint.

1. Push the repo to GitHub.
2. In Render choose **New > Blueprint**, select the repo and apply. Render builds the image (about 5 minutes).
3. When the service is live, sign in with the demo accounts below (`Demo!Pass123`).

On every start the container creates a fresh PostgreSQL cluster, applies the migrations and seeds the demo data (about
40 seconds). There is no persistent disk, so **the database is rebuilt on every deploy, restart or wake-up from sleep**;
anything created in the app is lost, and the demo is always in a known state. The site accepts connections only once
seeding is done. Set `Seed__TimeZoneId` (IANA id) in the Render dashboard to match your demo audience.

Optional environment variables: `Ai__Claude__ApiKey` (written insight digests) and `Bootstrap__PlatformAdminEmail` /
`Bootstrap__PlatformAdminPassword` (an extra platform administrator). Try the image locally with
`docker build -t smart-hospital . && docker run -p 8080:10000 smart-hospital`.

## Configuration

| Setting | Purpose |
|---|---|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection. Defaults to `localhost:5432`. |
| `Database:MigrateOnStartup` | Apply migrations at start. On in Development only. |
| `Seed:Demo` | Create demo data into an empty database. On in Development only. |
| `Bootstrap:PlatformAdminEmail` / `PlatformAdminPassword` | Creates the first platform administrator when none exists. Use this in production. |
| `Jobs:Forecasting` | Run the daily forecast job. On by default. |
| `Jobs:Reminders` | Send day-before reminders and close expired waitlist entries every 10 minutes. On by default. |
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
  SmartHospital.Infrastructure  EF Core (PostgreSQL), Identity, live-update bus, daily job, demo seeder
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

* Reminders and waitlist offers go to the in-app inbox and, when the patient has an address, to email; with no mail
  provider connected, email only reaches the log.

Not built from the original wish list: cross-hospital transfer suggestions for near-expiry stock (rebalancing works
between departments of one hospital), a learned ranking model, and a Dockerfile.
