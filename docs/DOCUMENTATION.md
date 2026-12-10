# SmartHospital: project documentation

## 1. What the project is

SmartHospital is a web application for hospital **operations**: who is available when, how long patients wait, and
whether the ointments and medicines a department needs are in stock. It is not a full hospital management system and it
stores **no clinical records** (no diagnoses, prescriptions or notes).

It comes from the project presentation (`Smart_Hospital_Doctor_Scheduling_AI_Project.pptx.pdf`):

| Problem in the presentation | What the system does about it |
|---|---|
| Unclear doctor availability | One central network. A doctor's schedule at every hospital is in one place and search shows real open slots. |
| Longer waiting times and missed appointments | Smart slot suggestions favour quieter sessions; a reminder goes out a day before each visit; cancelled places are offered to a waitlist; on the day, patients see how many are ahead and roughly when they will be seen; reception sees live queues; waiting time is measured and compared. |
| Inefficient ointment allocation (shortages, uneven distribution, wastage) | Stock is tracked per department against expected demand; shortages, expiry and unusual use raise alerts and drafted allocation requests; stock about to expire unused, or surplus the central pharmacy cannot replace, is suggested for a department that needs it. |

Objectives from the presentation, and where each lives:

1. **Centralise doctor schedules** (departments, hours, slots): Availability pages, schedule engine.
2. **Improve appointment management** (book, reschedule, track, avoid conflicts): booking service, reception board.
3. **Coordinate ointment allocation** (stock, usage, department needs): pharmacy pages, stock policies.
4. **Use data to support decisions** (AI): forecasts, slot suggestions, alerts, insights, and a list of scheduling and
   stock **bottlenecks** with a suggested next step.

The golden rule: **AI suggests, people decide.** Nothing clinical is automated, and no stock moves until a pharmacist
approves it.

## 2. Who uses it (roles)

| Role | Can do |
|---|---|
| **Visitor** (not signed in) | Search doctors, compare doctors and hospitals, read profiles and reviews, register a hospital. |
| **Patient** | Book, reschedule and cancel own appointments, join a doctor's waitlist, see their place in the queue on the day, rate completed visits, keep a profile (including preferred time of day). |
| **Doctor** | See today's queue across all hospitals, start and complete visits and log items used, manage weekly sessions, extra sessions and leave. |
| **Receptionist** | See today's board with live waiting times and the waitlist, check patients in, mark no-shows, book and move appointments for patients, register walk-ins. |
| **Pharmacist** | See stock, book deliveries, transfer stock, record use, wastage and counts, review allocation requests and rebalancing suggestions, handle alerts, see forecasts. |
| **Hospital admin** | Everything about their hospital's set-up: profile, departments, staff, doctors and their schedules, stock levels, insights, digest, audit trail. Can also view stock and the reception board. |
| **Platform admin** | Approve or suspend hospitals, maintain the shared item catalogue, see network totals and the platform audit trail. |

Access is checked on the **server** for every action, not just by hiding buttons. Staff are tied to one hospital, so a
receptionist at one hospital cannot read another's data.

## 3. Main workflows

### 3.1 Getting a hospital onto the network
1. Anyone fills in **Register your hospital**. A hospital in status *Pending* and its first administrator account are created.
2. The platform admin approves it (**Hospital approvals**). Only approved hospitals appear in search.
3. The hospital admin adds departments, then staff and doctors. Adding staff and doctors is blocked until approval, so an
   unapproved hospital cannot create accounts for other people's emails.
4. A doctor who already works elsewhere is **reused** (matched by email), not duplicated, and gets a second
   affiliation. This is what lets one doctor's availability span hospitals.

### 3.2 Finding and comparing
* **Find a doctor** filters by name or text, speciality, city, hospital, a date range in which they must have a free
  slot, minimum doctor rating, fee range and sort order.
* Each result shows the doctor and hospital ratings, the hospital's typical waiting time (measured, last 90 days),
  the fee and the next free time.
* **Compare** shows up to three doctors or hospitals side by side and highlights the best value in each row.

### 3.3 Booking
1. The patient chooses a doctor. The page shows up to four **suggested times**, each with its reasons, and every free time by day.
2. They confirm. The system checks the slot is still offered, the patient has no clash, and claims a seat.
3. If someone else took the last seat a moment earlier, the patient is told and the choices refresh.
4. Patient and doctor are notified, the reception board and any open slot picker update live.
5. The department's stock outlook is recalculated (see 3.6). Booking is **never** blocked by stock.

Rescheduling moves the booking to another slot of the same doctor in one step. Cancelling frees the seat, and the
waitlist hears about it (3.5a).

**Reminders.** About 24 hours before each confirmed visit the patient gets a reminder (in the app, and by email when an
address is known) asking them to cancel or move it if they can no longer come, so the place can go to someone else.
Visits booked less than a day ahead are not reminded, because the confirmation has only just been sent. Each visit is
reminded once, even if the job runs twice.

### 3.3a The waitlist
* When no time suits them, a patient joins a doctor's **waitlist** at one hospital for a range of dates (from the
  booking page). If there are already free times in those dates the system says so and asks them to book one instead.
* A place can open up when someone cancels or moves a visit, the doctor adds a session or an extra session, or leave is
  withdrawn. Each time, the people **waiting longest** are offered a **specific time** inside their dates, one person
  per free place, skipping times that clash with their other bookings.
* An offer is held for two hours against the rest of the waitlist, so the next cancellation goes to the next person.
  Anyone can still book the time directly: an offer is a message, not a reservation. The same time is never offered to
  the same person twice.
* Booking that doctor anywhere closes the patient's entry as *Booked*. Entries whose dates have passed close as
  *Expired*. A patient can wait for at most five doctors at once.
* Reception sees the waitlist on **Today's board**, longest first, with phone numbers, and can remove an entry.

### 3.4 The day of the visit
Confirmed -> **Checked in** (reception, same day) -> **In progress** (doctor) -> **Completed** (doctor), or **No-show**
(after the start time) or **Cancelled**. When completing, the doctor ticks the items used. They are deducted from the
department's stock (earliest expiry first) and become part of the history the forecasts learn from. The patient is then
invited to rate the visit. **Waiting time** is the time from the later of check-in and the booked start until the visit
begins.

On the day, **My appointments** shows the patient how many people are ahead of them on that doctor's list, how late the
doctor is running, and roughly when they will be seen. The delay is live once the clinic has started (the latest visit to
begin, or anyone checked in and still waiting past their time); before that it is the clinic's usual delay over the last
90 days. The estimate updates by itself as the doctor works through the list. Other patients appear only as a count.

### 3.5 When a doctor's plans change
A doctor adds leave or ends a weekly session. **Preview impact** lists the patients who would be affected before
anything is saved. On saving, those bookings are flagged "needs a new time", the patient gets a message with a suggested
alternative, and reception sees them in a list.

### 3.6 Stock and allocation
* Stock lives in **batches** (batch number, expiry date, quantity) at the central pharmacy and in each department.
* Each department has **rules** per item: a minimum level, a par (target) level, how many units an average visit uses,
  and a lead time in days.
* After bookings, cancellations, deliveries and consumption, the system compares **usable stock** (not expired) with the
  **expected need for the next 7 days** and raises alerts: *low stock*, *projected stock-out*, *expiry risk*,
  *unusual consumption*.
* If a department will be short, a **Suggested** allocation request is drafted with a quantity (enough to reach par plus
  use during the lead time). The pharmacist approves a quantity (stock transfers immediately from the central pharmacy to
  the department) or rejects with a reason.
* Whether a suggestion was accepted, changed or rejected is written to the audit trail.
* **Rebalancing between departments** (Allocation requests page). For each item the system compares departments. A
  department holding stock it will probably not use before expiry (within 30 days) is asked to pass it to a department
  that is short; this comes first because the stock is wasted otherwise. Plain surplus (above what a department needs) is
  suggested only for the part of a shortfall the central pharmacy cannot cover, because topping up from the centre is the
  normal route. A pharmacist can change the quantity and press **Transfer**, which moves earliest-expiry batches first and
  is audited as accepted or overridden.

### 3.7 Insights (hospital admin)
Headline figures (appointments, average wait versus the previous 30 days, no-show and cancellation rates, utilisation,
open alerts), **bottlenecks to watch**, weekly trend charts, a peak-hours heat map, per-department demand against
forecast, per-doctor utilisation, and stock use and waste. An optional **written weekly digest** summarises it in plain
English.

**Bottlenecks to watch** turns the figures into named problems, each with a suggested next step:

| Finding | Rule |
|---|---|
| Demand over capacity | Forecast or already-booked visits in a department over the next 14 days reach 90% of the places offered (critical at 100%, or when visits are expected but no sessions are scheduled) |
| Doctor fully booked | 90% or more of a doctor's places in the next 7 days are taken (at least 10 places offered) |
| Rising waits | A department's average wait is at least 10 minutes and 25% higher than the previous 30 days |
| Frequent no-shows | 12% or more of a department's visits were missed in the last 30 days (at least 20 visits) |
| Underused sessions | Fewer than 30% of a doctor's places were taken in the last 30 days (at least 30 offered) |
| Stock risk | Open low-stock or projected stock-out alerts |

## 4. Pages

| Route | Who | Purpose |
|---|---|---|
| `/` | Everyone | Search box, workspace shortcuts, hospitals in the network |
| `/search` | Everyone | Filter and sort doctors; tick to compare |
| `/compare` | Everyone | Side-by-side doctors or hospitals |
| `/doctors/{id}`, `/hospitals/{id}` | Everyone | Profiles with practices, stats and reviews |
| `/register-hospital` | Everyone | Hospital registration |
| `/Account/Login`, `/Account/Register`, `/Account/Manage/...` | Everyone | Sign in, register as patient, manage account |
| `/book/{affiliationId}` | Patient | Suggested and all free times, confirm booking, or join the waitlist |
| `/my/appointments` | Patient | Upcoming (with today's place in the queue), waitlist, history; reschedule, cancel |
| `/my/appointments/{id}/reschedule` | Patient, reception | Pick a new time |
| `/my/appointments/{id}/rate` | Patient | Rate doctor and hospital |
| `/my/profile` | Patient | Contact details, preferred time of day |
| `/doctor/queue` | Doctor | Today's visits: start, complete with items, no-show |
| `/doctor/schedule` | Doctor | Weekly diary across hospitals |
| `/doctor/availability` | Doctor | Weekly sessions, extra sessions, leave with impact preview |
| `/reception/today` | Receptionist, admin | Live board, check-in, no-show, cancel, "needs a new time", waitlist |
| `/reception/book` | Receptionist, admin | Find or register a patient, pick doctor and time |
| `/pharmacy/stock` | Pharmacist, admin | Stock by location, batches, transfers, use, wastage, counts, ledger |
| `/pharmacy/receive` | Pharmacist | Book a delivery into the central pharmacy |
| `/pharmacy/requests` | Pharmacist, admin | Approve or reject allocation requests; rebalance between departments; raise a new one |
| `/pharmacy/alerts` | Pharmacist, admin | Open alerts; acknowledge; re-check |
| `/pharmacy/forecast` | Pharmacist, admin | Forecast chart per department or item |
| `/admin/insights` | Hospital admin | Bottlenecks, dashboards and the AI digest |
| `/admin/doctors`, `/admin/doctors/{id}/schedule` | Hospital admin | Add doctors, edit, manage their schedules |
| `/admin/departments`, `/admin/staff`, `/admin/policies` | Hospital admin | Departments, staff accounts, stock levels |
| `/admin/hospital` | Hospital admin | Profile and audit trail |
| `/platform/hospitals`, `/platform/catalog`, `/platform/network` | Platform admin | Approvals, catalogue, overview and audit |

The navigation menu shows only what the signed-in roles may use.

## 5. The real-time and notification layer

* When something changes (a booking, check-in, stock movement, alert, request) the server publishes a small event on a
  **topic** (for example "hospital 1" or "doctor 3"). Open screens subscribed to that topic reload their data. That is why
  the reception board changes without refreshing and two browsers stay in step.
* **Notifications** are saved per user (bell icon in the top bar, with an unread count) and pushed live. Emails are
  written to the application log in Development (no mail provider is connected).

## 6. Data model

| Group | Entities |
|---|---|
| Network and people | Hospital, Department, Doctor, DoctorAffiliation (a doctor at a hospital and department, with slot length, patients per slot and fee), Patient, StaffMembership |
| Scheduling | ScheduleTemplate (weekly session), ScheduleException (leave or extra session) |
| Appointments | Appointment (with the time its reminder was sent), AppointmentStatusHistory, Rating, WaitlistEntry |
| Inventory | InventoryItem, StockLocation, StockBatch, StockMovement (ledger), DepartmentItemPolicy, AllocationRequest |
| AI and operations | ForecastResult, InventoryAlert, InsightDigest, Notification, AuditLog |
| Accounts | ASP.NET Core Identity tables (users, roles, claims, passkeys) |

Key points: slots are **computed, not stored**; all times are stored in **UTC** and each hospital has a time zone;
stock changes are **never edited in place** without a ledger line; ratings keep stored averages on doctor and
hospital for fast search.

## 7. Rules the system enforces

* A slot can never hold more patients than its capacity, even when many people book at once.
* A patient cannot hold two overlapping appointments.
* A doctor cannot have overlapping sessions across hospitals.
* Only offered future slots can be booked, up to 60 days ahead.
* Appointment states can only move in allowed directions (a cancelled visit cannot be revived).
* A rating is allowed only for a completed visit, once, by that visit's patient.
* A patient has at most one open waitlist entry per doctor-at-hospital (a filtered unique index), and at most five in all.
* A visit is reminded at most once (the reminder is claimed in the database before it is sent).
* Expired stock is never issued; stock never goes negative; two simultaneous issues cannot spend the same units.
* Staff and doctor accounts can be added only to an approved hospital.
* Every action checks the signed-in user's role and hospital.

## 8. AI features

| Feature | What it does | Technique |
|---|---|---|
| Demand forecasting | Predicts daily appointments per department and daily item use per department, 14 days ahead with a 95% range, refreshed about once a day | ML.NET singular spectrum analysis (SSA) competing with a day-of-week average; the better one on recent held-back days is used per series |
| Smart slot suggestions | Ranks free slots and explains each | Weighted score of soonness, preferred time of day, doctor rating, hospital rating, expected quietness and usual punctuality; at most two per doctor per day |
| Inventory alerts | Low stock, projected stock-out, expiry risk, unusual consumption, each with a suggested quantity | Threshold rules plus ML.NET spike detection |
| Stock rebalancing | Moves between departments for stock that would expire unused, or surplus the centre cannot replace | Expiry outlook per batch (first-expiry-first-out against expected daily use), then a greedy match of givers to takers |
| Operational insights | Peaks, waits, no-shows, utilisation, stock turnover and waste, forecast against actual | Aggregation of recent history |
| Bottleneck detection | Named scheduling and stock problems with a suggested next step | Explainable thresholds over the next 14 days' capacity and the last 30 days' trends |
| Queue estimate | People ahead and expected time to be seen, on the day | Live delay from today's visits, otherwise the clinic's usual delay |
| Weekly digest (optional) | Plain-English summary of the figures | Claude (`claude-opus-5-5`); sends only totals and rates, no names |

Measured accuracy on the demo data: appointment forecasts miss by about 28% on average on days that had visits
(MAPE). Stock-use forecasts miss by about 52%, which is expected because the daily numbers are small. See the viva guide for how these
figures are defined.

## 9. Configuration

All in `src/SmartHospital.Web/appsettings.json` (Development overrides in `appsettings.Development.json`).

| Setting | Meaning | Default |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection | `localhost:5432`, database `smarthospital` |
| `Database:MigrateOnStartup` | Apply migrations at start | `true` in Development |
| `Seed:Demo` | Fill an empty database with demo data | `true` in Development |
| `Seed:TimeZoneId`, `Seed:DemoPassword` | Demo time zone and password | computer's zone, `Demo!Pass123` |
| `Bootstrap:PlatformAdminEmail/Password` | Create the first platform admin if none exists | empty |
| `Jobs:Forecasting` | Run the daily forecast job | `true` |
| `Jobs:Reminders` | Run the reminder job (day-before reminders, closing expired waitlist entries) every 10 minutes | `true` |
| `Display:CurrencySymbol` | Shown before fees | `$` |
| `Ai:Recommendation:*` | Slot-ranking weights | 0.30, 0.20, 0.15, 0.10, 0.15, 0.10 |
| `Ai:Claude:ApiKey` / env `ANTHROPIC_API_KEY` | Enables the written digest | none (digest off) |
| `Ai:Claude:Model` | Model used for the digest | `claude-opus-5-5` |

## 10. Project layout

```
hospital-management-system/
  SmartHospital.slnx            solution
  dotnet-tools.json             pins the dotnet-ef tool
  README.md                     short overview
  docs/                         these documents
  src/
    SmartHospital.Domain/         entities and pure rules (no dependencies)         ~910 lines
    SmartHospital.Application/    use-case services, validation, interfaces           ~4,300 lines
    SmartHospital.Infrastructure/ database, Identity, live bus, job, demo seeder      ~1,400 lines
    SmartHospital.AI/             forecasting, spikes, slot ranking, insights, digest ~770 lines
    SmartHospital.Web/            Blazor pages and components, start-up               ~8,000 lines
  tests/
    SmartHospital.UnitTests/        68 tests
    SmartHospital.IntegrationTests/ 30 tests (real app, throwaway database)
```

Roughly 15,000 lines of application code plus tests. Details of how the layers fit together are in
[ARCHITECTURE.md](ARCHITECTURE.md).

## 11. Testing and verification

* **98 automated tests**, all passing: unit (slot engine, appointment and stock rules, alerts, forecasting, spike
  detection, slot ranking, queue estimates, rebalancing, bottleneck rules, digest privacy, Claude request handling,
  Blazor components) and integration (ten people booking one slot at the same moment, concurrent stock transfers, access
  isolation between hospitals, a full visit, stock-shortfall to approval, registration and approval gate, reminders sent
  once, waitlist offers in order, queue position on the day, rebalancing with its permissions, and slots for hospitals
  west of UTC).
* **Browser walkthrough** (done with a script, not kept in the repository): all pages loaded without errors, and the
  complete story (patient books, reception sees it live, pharmacist approves stock, doctor completes a visit, patient
  rates, leave impact, admin audit) ran with no console errors.

## 12. Limits and what is not built

* Email confirmation is off and no mail provider is connected; do not use real patient data.
* Live updates use an in-process bus, so run one server instance only.
* The written digest was tested against a local stand-in for the API, not the live service.
* The demo data is synthetic and purely weekly plus noise, so forecast accuracy on real data will differ.
* Waitlist offers are messages, not reservations: the system never books on a patient's behalf.
* Rebalancing works within one hospital. Moving near-expiry stock between hospitals is not built.
* Not built from the original wish list: cross-hospital stock transfers, a learned ranking model, SMS reminders, a
  Dockerfile.
