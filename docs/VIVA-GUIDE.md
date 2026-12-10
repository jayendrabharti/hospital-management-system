# Viva guide: everything used in SmartHospital

How to use this: Part 1 is the 60-second pitch. Part 2 lists every technology. Part 3 explains every concept in plain
language with the file to point at. Part 4 traces one request through the system. Part 5 is a bank of likely questions
with model answers. Part 6 is the honest list of weaknesses, so nobody is caught out. Part 7 is a glossary.

File paths are relative to the project root and open straight in the editor.

---

## Part 1. The pitch

**Problem.** Hospitals often work with disconnected, manual processes. Patients cannot see which doctor is free,
waiting times grow, and ointments are over-stocked in one department and missing in another.

**Solution.** One web platform where hospitals register into a network. Patients compare doctors and hospitals by real
availability, ratings and typical waiting, then book. The system suggests good slots, links bookings to the stock each
department will need, and keeps reception, doctors and pharmacy in sync live. AI forecasts demand, ranks slots, flags
stock problems and summarises operations. **AI only advises; staff decide.**

**Scale.** About 14,000 lines of code, 6 roles, about 30 screens, 79 automated tests, 20 demo doctors, 5 demo
hospitals, about 40,000 demo appointments.

---

## Part 2. Technology list

| Technology | Version | What we use it for | Why this one |
|---|---|---|---|
| **.NET 10 / C# 14** | SDK 10.0.403 | Whole application | Required by the brief ("dotnet framework"); modern, fast, one language front to back |
| **ASP.NET Core** | 10 | Web server, authentication, authorisation, dependency injection | Standard .NET web stack |
| **Blazor Web App (Interactive Server)** | 10 | User interface written in C# and Razor | One language for UI and logic; built-in real-time channel; no separate API needed |
| **SignalR** (inside Blazor Server) | 10 | The live connection between browser and server | Comes with Blazor Server; makes live updates natural |
| **MudBlazor** | 9.14.0 | Ready-made UI components (tables, dialogs, forms, navigation) | Consistent Material look, accessible, fast to build with |
| **Blazor-ApexCharts** | 8.0.0 | Charts (forecast, weekly trends) | Wraps ApexCharts; supports range areas, lines, bars |
| **Entity Framework Core** | 10.0.14 | Talking to the database from C# objects (ORM) | Standard .NET ORM; migrations; LINQ queries |
| **PostgreSQL** | 17 | The database | Free, open source, runs the same locally, in Docker and on Render |
| **ASP.NET Core Identity** | 10 | Users, passwords, roles, sign-in cookie | Secure, well-tested; hashes passwords for us |
| **FluentValidation** | 12.2.0 | Checking input (names, emails, ranges) with readable rules | Keeps validation out of pages and entities |
| **ML.NET + ML.NET TimeSeries** | 6.0.0 | Forecasting and spike detection (SSA) | Microsoft's own ML library, runs offline in C#, no Python needed |
| **Anthropic SDK (Claude)** | 13.16.0 | Optional plain-English weekly digest | Official C# SDK for Claude |
| **Bogus** | 35.6.5 | Generating fake names for demo data | Realistic, repeatable fake data |
| **xUnit** | 2.9.3 | Writing and running tests | Standard .NET test framework |
| **bUnit** | 2.15.2 | Testing Blazor components without a browser | Renders components in memory |
| **ASP.NET Core Mvc.Testing** | 10.0.14 | Hosting the real app inside integration tests | Tests the real thing, including the database |
| **dotnet-ef** | 10.0.14 | Command-line tool for migrations and database reset | Official EF Core tool |
| **Git** | n/a | Version control (repository initialised, nothing committed yet) | Standard |

Not part of the project but used to verify it: a scripted headless browser (Playwright with Edge) walked every page and
ran the demo story. That script is not in the repository.

---

## Part 3. Concepts explained

### 3.1 Architecture: layers and the dependency rule
The code is split into five projects. **Domain** (rules and entities) depends on nothing. **Application** (use cases)
depends only on Domain. **Infrastructure** (database, Identity) and **AI** depend on Application and Domain. **Web**
(screens) depends on all of them.
*Why:* the business rules (slot calculation, stock maths) can be tested without a database or a browser, and the
database can be swapped without touching the rules. *Where:* `src/SmartHospital.*`; `Application` declares interfaces
such as `IAppDbContext`, `IForecaster`, `ISlotRecommender`; the other projects implement them.

### 3.2 Dependency injection (DI)
Classes ask for what they need in their constructor and the framework supplies it. Registered in
`src/SmartHospital.Application/DependencyInjection.cs` and `Program.cs`.
*Lifetimes:* **scoped** (one per user circuit) for services such as `BookingService`; **singleton** (one for the whole
app) for the live-update bus, the database context factory and the account service.
*Why useful:* tests replace real pieces with fakes, for example a fixed clock and a fake signed-in user.

### 3.3 Blazor Web App, Interactive Server, SignalR
* **Blazor** lets us build web pages with C# and Razor (`.razor` files) instead of JavaScript.
* **Interactive Server** mode keeps the page's code running **on the server**. The browser keeps a **SignalR**
  connection (a persistent two-way channel, usually WebSocket). Clicks go to the server, the server works out what
  changed on the page and sends back only the differences. The server-side session is called a **circuit**.
* **Static server-side rendering (SSR)** is used for the sign-in and registration pages, which are plain HTML forms
  (needed because signing in sets a cookie, which cannot be done over the live connection). Switch in
  `Components/App.razor`.
* **Prerendering:** pages are first rendered as HTML for a fast first paint, then become interactive.
*Trade-off versus Blazor WebAssembly:* server mode needs a live connection and memory per user, but gives simpler
security (code never reaches the browser), no separate API, and real-time for free.

### 3.3a MudBlazor and charts
MudBlazor supplies the components (`MudTable`, `MudDialog`, `MudSelect`...). Our own reusable pieces are in
`src/SmartHospital.Web/Components/Shared` (for example `SlotPicker`, `DoctorCardView`, `StatTile`, `PeakHoursHeatmap`,
`ForecastChart`). Colours come from the presentation: navy, teal, blue, amber (`Services/Presentation.cs`).
Charts use one hue per job: blue for actual data, amber for the forecast, grey for the "what we would have predicted"
line, and a one-hue light-to-dark scale for the heat map. The heat map is a real table with the number in every cell, so
it does not rely on colour alone.

### 3.4 Identity, roles, claims and authorisation
* **Authentication** = who you are. ASP.NET Core Identity stores users, **hashes** passwords (never stores them
  readable), and issues an encrypted **cookie** after sign-in.
* **Claims** are facts in the cookie (user id, email, role names, full name). We add the full name claim in
  `Infrastructure/Identity/UserAccountService.cs`.
* **Authorisation** = what you may do. Pages use `[Authorize(Roles = ...)]`, but **real enforcement is in the services**:
  `AccessGuard` (`Application/Common/AccessGuard.cs`) checks the role and, for staff, a `StaffMembership` row proving
  they belong to that hospital. Hiding a button is not security; this is.
* **Security stamp revalidation:** the circuit re-checks the user every 30 minutes (`IdentityRevalidatingAuthenticationStateProvider`),
  so a removed role takes effect.
* **Temporary passwords:** when an admin adds a new person, the system generates a random one-time password and shows
  it once. An existing account's password is never changed.
* **Anti-forgery tokens** protect the sign-out form.

### 3.5 Entity Framework Core and the database
* **ORM:** C# classes (`Appointment`, `Hospital`...) map to tables. We write LINQ (`db.Appointments.Where(...)`) and EF
  writes the SQL.
* **Code first and migrations:** the model in `Infrastructure/Data/AppDbContext.cs` is the source; the migration
  `Data/Migrations/..._InitialCreate.cs` creates the tables. In Development it is applied automatically at start-up.
* **DbContext factory:** a Blazor circuit lives for a long time, so holding one DbContext open would go stale and leak.
  Each service call creates a short-lived context from `IAppDbContextFactory`.
* **`AsNoTracking`** for read-only queries (faster). **`Include`** to load related rows. **Split queries** to avoid a
  huge join. **`ExecuteUpdate`** for one-statement updates (rating averages).
* **UTC converter:** a value converter marks every stored date as UTC, because PostgreSQL `timestamptz` refuses dates of unknown kind.
* **Delete behaviour:** relations default to "restrict", so deleting something never silently deletes records; only
  child rows (status history, weekly sessions, exceptions) are removed with their parent.
* **Indexes that carry rules**, see 3.7.

### 3.6 Time handling
Times are stored in **UTC**. Each hospital has an **IANA time zone** name (for example `Asia/Kolkata`). Weekly sessions are
written in the hospital's local clock time ("09:00") and converted when slots are made. Conversion handles **daylight
saving**: a local time that does not exist (the clock jumped forward) is skipped
(`Domain/Scheduling/HospitalTime.cs`). Code uses an injected `TimeProvider` instead of `DateTime.Now`, so tests can set the clock.

### 3.7 Concurrency: how double booking is impossible
This is the most important design point.

* A slot has **capacity** N (usually 1). Each booking takes a **seat number** 1..N.
* The database has a **filtered unique index** on `(AffiliationId, StartUtc, SeatNo)` that applies only to appointments
  that hold their seat (`IsActive = 1`). Two people claiming the same seat at the same instant: one insert succeeds, the
  other fails with a unique-key violation.
* On failure, `BookingService.SeatAsync` re-reads the slot and tries the next free seat. After `capacity + 1` tries it
  tells the patient the slot has filled. **The database, not application code, is the guard**, so it holds even with many
  server threads.
* Another unique index `(PatientId, StartUtc)` stops one patient taking the same start twice; a query checks overlapping
  times of different lengths.
* **Optimistic concurrency** uses a **row version** column on appointments and stock batches. If two users change the
  same row, the second save fails and is retried or reported ("this appointment just changed").
* Moving a booking changes the old and new appointment in **one** `SaveChanges`, which is one database transaction.
* Stock issue (`Application/Inventory/StockLedger.cs`) retries up to 4 times when a batch changed underneath it.
* **Proof:** the integration tests start ten bookings for one slot at the same moment, with capacity 1 and 3, and assert
  exactly that many succeed. Another test runs five simultaneous transfers of 4 units from a 10-unit batch and asserts
  no units are spent twice.

### 3.8 The slot engine (computed availability)
`Domain/Scheduling/SlotEngine.cs` is pure logic. For each date: take the weekly sessions that apply, add one-off extra
sessions, cut each into slots of the doctor's slot length, drop overlapping slots, remove anything inside leave, convert
to UTC (skipping non-existent daylight-saving times), drop slots in the past, and drop slots already full.
*Why computed instead of stored:* nothing to keep in sync when a schedule changes; leave and extra sessions just work;
no millions of slot rows.

### 3.9 State machine for appointments
`Domain/Appointments`: Confirmed -> CheckedIn -> InProgress -> Completed; Confirmed or CheckedIn -> Cancelled or NoShow;
Confirmed -> Rescheduled. Illegal moves throw. Every move is written to `AppointmentStatusHistory` (who, when).
Cancelled, Rescheduled and NoShow **release the seat** (`IsActive` becomes false).
**Waiting time** = start of visit minus the later of (check-in time, booked start), never negative.

### 3.10 Stock mathematics (Domain/Inventory/StockRules.cs)
* **FEFO** (first-expiry, first-out): issue from the batch that expires soonest; expired batches are never issued.
* **Days of cover** = usable stock / average daily use.
* **Minimum** (reorder trigger), **par** (target level), **lead time** (days a delivery takes).
* **Suggested reorder** = par - on hand + expected use during the lead time (never below zero).
* **Expected need (7 days)** = the **larger** of: (confirmed appointments x units per visit) and (forecast use). We take the
  larger, not the sum, because the forecast already includes the use caused by bookings; adding both counts it twice.
* **Alerts:** low stock (below minimum); projected stock-out (days of cover below the lead time, or expected need above
  stock); expiry risk (a batch expiring within 30 days that expected use will not clear); expired stock (critical);
  unusual consumption (spike).
* The ledger (`StockMovement`) is append-only: receipt, transfer, consumption, wastage, adjustment. Current quantities
  are on batches; the ledger is the audit history and feeds forecasts.
* **Monitor** (`StockMonitor`) recomputes after every booking, cancel, delivery, transfer and consumption. It creates,
  updates or auto-resolves alerts and drafts or withdraws system suggestions. A static semaphore makes sure only one
  check runs at a time, and unique indexes (one open system suggestion per department and item; one open alert per
  condition) prevent duplicates even if two checks collide. A person's rejection is respected for a day.

**Rebalancing between departments** (`Rebalancer.Plan`): for each item, departments above what they need, or holding
stock that will expire before they use it (`StockMath.ExpiryOutlook`, the same calculation the expiry alerts use), give to
departments below target. Expiring stock goes first because it is wasted otherwise; ordinary surplus moves only for the
part the central pharmacy cannot cover. The pharmacist presses Transfer.

### 3.11 Live updates
* `IRealtimeBus` (publish/subscribe) in `Infrastructure/Services/RuntimeServices.cs`. Services publish events to
  **topics** such as `hospital:1`, `doctor:3`, `user:<id>`.
* A screen that inherits `LiveComponentBase` (`Web/Components/Shared`) subscribes and reloads when an event arrives. Bursts
  are merged (several events from one action reload once), and the reload is marshalled onto the screen's own context
  with `InvokeAsync`, which Blazor requires.
* Handlers run on a separate task, so a slow screen never slows the action that caused the update.
* *Limit:* it is in memory, so it only works with one server instance (scaling out needs a SignalR backplane or message broker).

### 3.12 Background work
`Infrastructure/Services/ForecastJob.cs` is a `BackgroundService` with a `PeriodicTimer`. It wakes hourly, and if no
forecast has been produced today it runs all forecasts, spike checks and stock checks. It also runs once after seeding.

`Infrastructure/Services/ReminderJob.cs` wakes every 10 minutes, sends day-before reminders and closes waitlist entries
whose dates have passed. Both steps are safe to repeat: a reminder is claimed with a conditional database update
(`WHERE ReminderSentAtUtc IS NULL`) before it is sent.

### 3.12a Waitlist, reminders and the queue estimate
* **Reminders** reduce no-shows (the brief's "missed appointments"). One per visit, about 24 hours ahead, not for visits
  booked less than a day ahead.
* **Waitlist** (`Application/Appointments/WaitlistService.cs`): patients wait for a doctor between two dates. Anything
  that frees a place calls `OfferOpeningsAsync`: free places are matched to the longest-waiting patients, one each,
  skipping clashes, never repeating an offer, and holding an offer from the rest of the list for two hours. It is a
  message, not a reservation: the patient still books.
* **Queue estimate** (`Domain/Appointments/Waitlist.cs`, `QueueRules`): on the day, people ahead on the same list, how
  late the doctor runs (live, or the 90-day usual), and an expected time that is never in the past. Other patients are
  only counted, never named.

### 3.13 Validation and results
* **FluentValidation** rules, for example "email must be valid", "slot length 5 to 120 minutes".
* **Result pattern:** expected failures ("slot just filled") return a `Result` with a message instead of throwing
  exceptions; exceptions are for programming errors and for `ForbiddenException` (not allowed).

### 3.14 AI part 1: forecasting
**Goal:** predict, per series, the next 14 days: (a) appointments per department per day, (b) units of each item used per
department per day.
**Data:** the last 180 days, one number per day (zero when nothing happened), starting at the first day with activity.

**Candidate A, ML.NET SSA (Singular Spectrum Analysis).** Idea in plain words: slide a window (14 days) over the history
to build a table of overlapping chunks; decompose that table (singular value decomposition) into components ranked by
importance; the strong ones are the trend and the weekly rhythm, the weak ones are noise; keep the strong ones and
continue the pattern forward. It also gives a 95% range. Settings used: window 14 (7 if under 63 days of history), series
length 4 windows, horizon 14, confidence 0.95 (`AI/Forecasting/DemandForecaster.cs`).
**Candidate B, weekday average.** The forecast for a Monday is the average of the last four Mondays. The range is plus or
minus 1.96 standard deviations.
**Choosing (champion versus challenger).** For each series both models are scored on up to two recent two-week windows they
did not see (rolling origin); the one with the smaller total absolute error is used. Under 28 days of history (or if SSA
fails) the average is used.
**Backtest error shown to users (MAPE).** The whole procedure, including choosing the model, is run on data up to 14 days
ago and compared with what really happened. MAPE = average of |actual - predicted| / actual over days with actual > 0.
**Why we did this:** our first version always used SSA. A forecast-versus-actual overlay on the chart showed it
overshooting on one series, so we measured it. Over 88 series and four rolling windows the plain weekday average won
(total error 16% against 20% for appointments, 38% against 49% for consumption). Now SSA is used on 12 of 88 series
and the average on 76. Our demo data is purely weekly plus noise, which favours the simple average; real data with
trends may favour SSA. A unit test shows a growing series is given to SSA.
**Why MAPE looks high for stock use:** daily numbers are small, such as 1 or 2 units, so being 2 units off is 100% off.
That is inherent noise, not a broken model. Total error (WAPE) is a gentler view.

### 3.15 AI part 2: spike detection
`AI/Forecasting/ConsumptionSpikeDetector.cs`. ML.NET `DetectSpikeBySsa` models the series and flags points that are
unusually high (confidence 98, p-value history 30, weekly seasonality 7, positive side only). **We then keep a spike only
if** the day is at least 1.8 times and at least 4 units above the median of the same weekday over the previous 8 weeks.
The second test stops tiny counts causing alarms. Needs at least 35 days of history.

### 3.16 AI part 3: smart slot suggestions
`AI/Recommendation/SlotRecommender.cs`. Each free slot gets a score from 0 to 1, a weighted average (weights in
`appsettings`, shown here as defaults):

| Factor | Weight | Meaning |
|---|---|---|
| Soonness | 0.30 | Sooner is better, fading to zero at 14 days |
| Time match | 0.20 | Matches the patient's preferred time of day (morning before 12, afternoon 12 to 17, evening after) |
| Doctor rating | 0.15 | Rating / 5; unrated counts as 0.6 |
| Hospital rating | 0.10 | Same |
| Quietness | 0.15 | 1 minus expected load, where load blends how full the doctor already is with forecast department demand against capacity |
| Punctuality | 0.10 | How late the doctor's sessions usually start (30 minutes late = worst) |

The top four are shown, **at most two per doctor per day** so they are real choices, and **each lists its reasons** ("Earliest
available", "Matches your morning preference", "Highly rated doctor (4.6)"). Slots overlapping the patient's own
appointments are removed. *Why a transparent score and not a trained model:* staff and patients can see why; there is no
labelled data to train on; weights are tunable. A learned ranking model is listed as future work.

### 3.17 AI part 4: insights and the digest
* `AI/Insights/InsightsAggregator.cs` computes the dashboard figures (peak-hour counts by weekday and hour for 90 days,
  12 complete weeks of waits and counts, no-show rate, cancellation rate, utilisation = seats taken / seats offered,
  stock turnover and wastage).
* **Digest** (`AI/Narration/InsightNarrators.cs`): the aggregated figures are turned into anonymous JSON (hospital name
  removed, doctors renamed "Doctor 1", "Doctor 2"), sent to Claude model `claude-opus-5-5` with a system prompt asking for
  four sections (headline, what changed, risks, suggested actions), quoting figures and staying on operations. Settings:
  medium reasoning effort, and a server-side **fallback** so a declined request is retried on another model.
  The reply is stored with the model name, shown with an "AI-generated, verify" label, and drawn through a small
  renderer that **encodes everything as text** (`DigestView.razor`), so model output can never inject HTML or scripts.
  Without an API key a "null" narrator is registered and the button is disabled.
* *Privacy by design:* no names, ids or patient data leave the server, only totals and rates.
* **Bottlenecks** (`AI/Insights/BottleneckDetector.cs`): plain thresholds turn the figures into named problems with a
  next step. Demand at 90% or more of the next 14 days' places, a doctor 90% booked for the next week, waits up 25% to
  10 minutes or more, no-shows at 12% or more, doctors under 30% used, and open stock-out alerts. It is a pure function,
  unit-tested with hand-made inputs. Findings that name a doctor are marked and only their kind and department go to the
  digest.

### 3.18 Audit trail and guardrails
`AuditLog` records significant actions: hospital approvals, staff changes, stock wastage and counts, alert handling,
**recommended slots accepted**, **AI suggestions accepted, overridden or rejected**, digest generation. Every AI output is
a suggestion; no allocation or clinical decision is automated. This mirrors the presentation's closing statement.

### 3.19 Demo data
`Infrastructure/Seeding`. Generated with Bogus and fixed random seeds for repeatable names and patterns, dated relative to
today. Full description in [DEMO-DATA.md](DEMO-DATA.md).

### 3.20 Testing strategy
* **Unit tests (68)** target the pure logic and AI components, with no database.
* **bUnit component tests** render Blazor components in memory, for example checking that model-written text is never
  treated as HTML.
* **Claude tests** run the real client against a tiny local web server posing as the API, so the request body, headers,
  refusal handling and error handling are checked with no key and no cost.
* **Integration tests (30)** start the real application (`WebApplicationFactory`) on a fresh, throwaway PostgreSQL database
  with a **fake clock** and a **fake signed-in user** swapped in through DI. They test the behaviours that matter: races,
  permissions, whole workflows.
* The tests found real behaviour to protect (for example the approval gate was added and then covered by a test).

---

## Part 4. One request, step by step: "patient books a slot"

1. Patient opens `/book/{id}`. `Book.razor` asks `PatientService` for the patient's profile and shows `SlotPicker`.
2. `SlotPicker` calls `RecommendationService` (asks `AvailabilityService` for slots, loads ratings, load, punctuality,
   passes candidates to `SlotRecommender`) and `AvailabilityService` for the full list. It subscribes to live changes.
3. Patient clicks a time, adds a reason, presses **Confirm**. `BookingService.BookAsync` runs.
4. It checks: signed in; slot in the future and within 60 days; doctor active at an approved hospital; patient exists;
   reason length.
5. `SeatAsync` loops: recompute the slot's free seats; check the patient has no overlapping appointment; pick the lowest free
   seat; create the appointment with its first history entry; `SaveChanges`.
6. If the unique index rejects it (someone was faster), the loop tries again; if no seat remains, "slot just filled".
7. On success: `AppointmentEvents` publishes events to hospital, doctor, department and patient topics, so open
   reception boards and slot pickers refresh. `Notifier` saves notifications for patient and doctor and pushes them to
   their bell icons. The "recommended slot accepted" choice is audited.
8. `StockMonitor` re-evaluates the department's stock for the next 7 days and may create or update alerts and a
   suggestion. A failure there is logged and never undoes the booking.
9. The patient is sent to `/my/appointments`.

---

## Part 5. Likely viva questions, with model answers

### About the project
**Q1. What problem does your project solve?**
Disconnected hospital processes: patients cannot see doctor availability across hospitals, waiting is long, and
ointment stock is misallocated. We centralise schedules, booking and stock, and add AI suggestions to support decisions.

**Q2. Is this a complete hospital management system?**
No, by design. It has no clinical records, billing or wards. It focuses on scheduling, waiting and stock, as the
presentation describes.

**Q3. Who are the users?**
Six roles: patient, doctor, receptionist, pharmacist, hospital admin and platform admin, plus anonymous visitors who can
search and compare.

**Q4. Why only ointments in the brief but "medicines and supplies" in the system?**
We chose a general medical inventory with ointments as one category, so it is useful in practice. The demo focuses on
ointments to match the presentation (8 of the 12 items).

**Q5. How does a doctor's availability across several hospitals work?**
A doctor is one record. An *affiliation* links the doctor to a hospital and department with slot length, capacity and
fee. Search combines all affiliations, and a doctor cannot be given overlapping sessions at two hospitals.

### Architecture and technology
**Q6. Why Blazor?** One language (C#) for UI and server, built-in real-time through SignalR, simple security because logic
stays on the server, no separate API project. Trade-off: needs a live connection per user.

**Q7. What is SignalR / a circuit?** SignalR is the persistent two-way connection; the circuit is the server-side
session for one browser tab that keeps component state.

**Q8. Why PostgreSQL and EF Core?** Strong transactions and unique indexes, which our booking rules rely on; EF Core gives
migrations and type-safe queries. PostgreSQL is free and runs in one Docker container next to the app on Render.

**Q9. What is the layered (clean) architecture and why?** Domain at the centre with no dependencies, Application around it,
Infrastructure and UI outside. It makes the rules testable and lets us change database or UI without changing the rules.

**Q10. What is dependency injection and where do you use it?** Classes receive their dependencies instead of creating
them. We use it everywhere, and tests swap in a fake clock and fake user.

**Q11. Why a DbContext factory?** A Blazor circuit lives for minutes or hours; one long-lived context would hold stale
data and risk concurrency errors, so each operation uses a short-lived context.

**Q12. Why `async/await`?** Database and network calls take time; async frees the thread to serve other users meanwhile.

**Q13. What is a migration?** A versioned script generated from the model that creates or changes the database schema,
so every machine builds the same database.

### Booking and concurrency
**Q14. How do you stop two people booking the same slot?** A seat number per booking and a database filtered unique index
on affiliation, start time and seat for active appointments. A second claim violates the index, we retry the next seat or
say the slot is full. A test fires ten simultaneous bookings at one slot and asserts only the capacity succeeds.

**Q15. Why not just check "is the slot free?" in code first?** Between the check and the insert another request can slip in
(a race condition). Only the database can make "check and claim" atomic.

**Q16. What is optimistic concurrency?** We assume conflicts are rare, keep a row version, and if the row changed since we
read it the save fails and we retry or report it. We use it on appointments and stock batches.

**Q17. Why are slots computed instead of stored?** Nothing to keep in sync when schedules, leave or extra sessions change, and
no huge table of future slots.

**Q18. How do you handle time zones and daylight saving?** UTC storage, per-hospital IANA zone, local-time schedules converted
at slot generation, and skipping times that do not exist when clocks jump forward.

**Q19. What happens when a doctor goes on leave with bookings?** A preview lists affected patients; on saving, the bookings are
flagged, patients get a message with a suggested alternative, and reception sees a list.

**Q20. How is waiting time measured?** Visit start minus the later of check-in and the booked time, never below zero.
Hospitals' typical waits (last 90 days) appear on search and comparison.

### Inventory
**Q21. What is FEFO and why?** First-expiry-first-out: use the batch that expires soonest, to reduce waste. Expired batches are
never issued.

**Q22. How do you decide a department needs more stock?** Compare usable stock with the larger of (booked visits x units per visit)
and the forecast use over 7 days, and with minimum and lead-time rules. If short, we alert and draft a quantity.

**Q23. Why the larger of two estimates, not the sum?** The forecast already contains the use caused by bookings, so adding
both would count the same ointment twice.

**Q24. Does the system move stock by itself?** No. It only suggests. A pharmacist approves a quantity, which transfers stock in
one step. Accept, override or reject is audited.

**Q25. How do you prevent negative or double-spent stock?** A database check constraint (`quantity >= 0`), a row version on
batches, retries, and an append-only ledger. A test runs concurrent transfers.

### AI
**Q26. What AI is in the project and is it "real" AI?** Four things: time-series forecasting and spike detection with ML.NET
(machine learning), explainable slot scoring (rule-based ranking), threshold alerts, and an optional large-language-model
(Claude) digest. We choose the simplest effective method for each and say so.

**Q27. Explain SSA simply.** It turns the history into overlapping chunks, uses a matrix decomposition to separate strong
repeating patterns (trend, weekly cycle) from noise, and extends the pattern forward.

**Q28. Which is better, SSA or a simple weekday average?** We measured. On our demo data the weekday average won on most
series (16% against 20% total error for appointments), so each series automatically uses whichever did better on days it had not
seen. The demo data is weekly-plus-noise, so real data with trends may favour SSA.

**Q29. What is MAPE and why is yours not tiny?** Average of |actual - predicted| / actual over days with activity. Appointment
forecasts are about 28%, stock-use about 52%. Daily counts are small and random, so even a perfect model cannot be exact.
We report it honestly and show the forecast against what really happened.

**Q30. What is a backtest?** Pretend it is 14 days ago, forecast, then compare with what actually happened. We include the
model choice in this test so the number is fair.

**Q31. How are slot suggestions explainable?** A weighted score with fixed factors; each suggestion lists the factors that
helped it. Weights are configuration.

**Q32. What does the Claude digest receive?** Only totals and rates: no hospital name, no patient data, doctors renamed to
numbers. The output is marked AI-generated and is displayed as plain encoded text.

**Q33. What if there is no API key?** A null implementation is used, the button is disabled, and everything else works.

**Q34. How do you keep AI safe in a hospital setting?** Suggestions only, final decisions by authorised staff, audit of every
acceptance or override, no clinical content.

**Q35. Is the Claude integration tested?** The request and error handling are tested against a local stand-in server. It has not
been run against the live service because no key was available during development, so it should be tried once with a key.

### Security and quality
**Q36. How is access controlled?** Roles from Identity, plus a hospital membership check in every service through
`AccessGuard`. Pages hide what you cannot use, but the server enforces it. Tests prove one hospital's receptionist cannot read
another's board.

**Q37. How are passwords handled?** Identity hashes them. Admin-created accounts get a random one-time password shown once.

**Q38. How do you prevent a fake hospital abusing the system?** New hospitals are *pending* and invisible. Adding staff or doctors
is blocked until the platform admin approves, so a fake hospital cannot create accounts for other people's emails.

**Q39. Cross-site scripting (XSS)?** Razor encodes output by default; model-written digest text goes through a renderer that only
creates plain elements from encoded text. A component test checks `<script>` is not rendered.

**Q40. What is validated and where?** FluentValidation for inputs, domain rules in entities and services, database constraints
as the final guard.

**Q41. What testing did you do?** 68 unit tests, 30 integration tests on the real app with a throwaway database, plus a
scripted browser walk of every page and the full demo story.

**Q42. What bugs did testing find?** (a) The first demo data had too few patients, so some doctors got almost no bookings; fixed
and noticed on the utilisation table. (b) The forecast overlay revealed SSA overshooting, which led to the measured
champion-versus-challenger approach. (c) A forecast on a spiked series showed 135% error, so the demo default now points
at a normal series. (d) We found and closed an account-creation risk for unapproved hospitals. (e) A test with a
hospital in Los Angeles showed that at 4 pm local time, after midnight UTC, search said the next free time was tomorrow
even though 4:30 pm was open: "today" was taken from the UTC date. Fixed, and the test now guards it.

### Limits and future work
**Q43. What are the limitations?** No email confirmation or mail provider; live updates assume one server instance; demo data is
synthetic and simpler than reality; digest not tested live; forecasts on real data need tuning.

**Q44. What would you add next?** Suggestions to move near-expiry stock between hospitals (it works between departments
today), SMS reminders, a learned ranking model from accepted suggestions, a Dockerfile, email confirmation, and a
backplane for scaling out.

**Q44a. How does the project reduce missed appointments and waiting?** A reminder a day ahead asks people to cancel if
they cannot come; the freed place is offered to the waitlist, longest waiting first; slot suggestions favour quieter
sessions; and on the day patients see how many are ahead and when they will likely be seen, so they need not arrive
early and sit.

**Q44b. Why doesn't the waitlist book the place automatically?** People decide: booking someone who may no longer want
the time would turn a cancellation into a no-show. The offer goes to one person per place and is held from the rest of
the list for two hours, but anyone can still book it, so the place is not left empty.

**Q44c. How does the system deal with "uneven distribution" of ointments?** Rebalancing compares departments of a hospital.
Stock one department will not use before it expires goes to one that is short; plain surplus moves only when the central
pharmacy cannot cover the gap. A pharmacist confirms each transfer, and it is audited.

**Q44d. How are bottlenecks identified?** Thresholds over the next 14 days' capacity against forecast and booked demand,
and over the last 30 days' waits, no-shows and utilisation, plus open stock alerts. Each finding has a suggested step.
We chose thresholds over a model so every finding can be explained.

**Q45. How would it scale?** Add a SignalR backplane (Redis) or broker in place of the in-memory bus, run several instances
behind a load balancer, move the database to a managed PostgreSQL service, and add caching for search.

**Q46. How would you handle real patient data?** Turn on email confirmation and two-factor, encrypt at rest, add data-retention
rules and access logging for reads, security review, and legal compliance for your region.

**Q47. How is the project run?** `dotnet run --project src/SmartHospital.Web`. See [RUN-AND-STOP.md](RUN-AND-STOP.md).

---

## Part 6. Weak spots to know before you are asked

* The Claude digest was never run against the live API (tested only with a local stand-in).
* Forecast error is sizeable on small daily counts; it is explained, not hidden. Demo data is generated, not real.
* SSA is the "ML" headline but wins on only 12 of 88 demo series; the honest line is "it competes, and the better model is used."
* Email confirmation and mail delivery are not set up; the demo password is shared and for Development only.
* The live update bus is in memory (single server).
* Overlap checks between a doctor's hospitals compare local clock times, assuming they are in one region.
* The scripted browser verification is not in the repository, so it cannot be re-run by others.
* Nothing is committed to Git yet.

## Part 7. Numbers to remember

| Fact | Value |
|---|---|
| Roles | 6 (plus visitor) |
| Projects | 5 source + 2 test |
| Code | about 14,000 lines (Domain 730, Application 3,800, Infrastructure 1,300, AI 600, Web 7,800) |
| Tests | 79 (54 unit, 25 integration), all passing |
| Demo | 5 hospitals, 24 departments, 20 doctors (28 affiliations), 900 patients, about 40,000 appointments, 12 items |
| Forecast | 88 series, 14-day horizon, 95% range, 180-day history |
| Forecast winners | SSA on 12 series, weekday average on 76 |
| Forecast error | appointments about 28% (MAPE), stock use about 52% |
| Slot suggestion weights | 0.30, 0.20, 0.15, 0.10, 0.15, 0.10 |
| Booking horizon | 60 days |
| Stock look-ahead | 7 days; expiry warning 30 days; usage history 28 days |
| Claude model | `claude-opus-5-5`, medium effort |

## Part 8. Glossary

| Term | Meaning |
|---|---|
| **API key** | A secret that lets a program call a paid service |
| **Audit trail** | A permanent record of who did what and when |
| **Backtest** | Testing a forecast on past data it did not see |
| **Circuit** | The server-side session of one Blazor browser tab |
| **Claims** | Facts about the signed-in user stored in the cookie (id, roles, name) |
| **Concurrency** | Many users acting at the same time |
| **DI (dependency injection)** | The framework supplies a class's dependencies |
| **DST** | Daylight saving time; clocks jump and some local times do not exist |
| **EF Core / ORM** | Library mapping C# objects to database tables |
| **FEFO** | First-expiry, first-out |
| **Filtered unique index** | A uniqueness rule that applies only to rows matching a condition |
| **Horizon** | How many days ahead a forecast looks |
| **IANA time zone** | Standard names such as `Asia/Kolkata` |
| **Ledger** | Append-only list of every stock movement |
| **Lead time** | Days a delivery takes to arrive |
| **LLM** | Large language model, such as Claude |
| **MAPE / WAPE** | Percentage forecast error (per day / weighted by volume) |
| **Migration** | A versioned database schema change |
| **ML.NET** | Microsoft's machine-learning library for .NET |
| **Optimistic concurrency** | Detect conflicting edits with a row version and retry |
| **Par level** | Target stock level to restock up to |
| **PII** | Personally identifiable information |
| **RBAC** | Role-based access control |
| **Rolling origin** | Backtesting at several past cut-off dates |
| **SignalR** | Persistent two-way web connection used by Blazor Server |
| **SSA** | Singular spectrum analysis, a time-series method |
| **SSR** | Server-side rendering of plain HTML |
| **TimeProvider** | .NET clock abstraction that tests can control |
| **UTC** | Universal time used for storing instants |
