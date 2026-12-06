# SmartHospital: project documentation

## 1. What the project is

SmartHospital is a web application for hospital **operations**: who is available when, how long patients wait, and
whether the ointments and medicines a department needs are in stock. It is not a full hospital management system and it
stores **no clinical records** (no diagnoses, prescriptions or notes).

It comes from the project presentation (`Smart_Hospital_Doctor_Scheduling_AI_Project.pptx.pdf`):

| Problem in the presentation | What the system does about it |
|---|---|
| Unclear doctor availability | One central network. A doctor's schedule at every hospital is in one place and search shows real open slots. |
| Longer waiting times | Smart slot suggestions favour quieter sessions; reception sees live queues; waiting time is measured and compared. |
| Inefficient ointment allocation | Stock is tracked per department against expected demand; shortages, expiry and unusual use raise alerts and drafted allocation requests. |

Objectives from the presentation, and where each lives:

1. **Centralise doctor schedules** (departments, hours, slots): Availability pages, schedule engine.
2. **Improve appointment management** (book, reschedule, track, avoid conflicts): booking service, reception board.
3. **Coordinate ointment allocation** (stock, usage, department needs): pharmacy pages, stock policies.
4. **Use data to support decisions** (AI): forecasts, slot suggestions, alerts, insights.

The golden rule: **AI suggests, people decide.** Nothing clinical is automated, and no stock moves until a pharmacist
approves it.

## 2. Who uses it (roles)

| Role | Can do |
|---|---|
| **Visitor** (not signed in) | Search doctors, compare doctors and hospitals, read profiles and reviews, register a hospital. |
| **Patient** | Book, reschedule and cancel own appointments, rate completed visits, keep a profile (including preferred time of day). |
| **Doctor** | See today's queue across all hospitals, start and complete visits and log items used, manage weekly sessions, extra sessions and leave. |
| **Receptionist** | See today's board with live waiting times, check patients in, mark no-shows, book and move appointments for patients, register walk-ins. |
| **Pharmacist** | See stock, book deliveries, transfer stock, record use, wastage and counts, review allocation requests, handle alerts, see forecasts. |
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

Rescheduling moves the booking to another slot of the same doctor in one step. Cancelling frees the seat.

### 3.4 The day of the visit
Confirmed -> **Checked in** (reception, same day) -> **In progress** (doctor) -> **Completed** (doctor), or **No-show**
(after the start time) or **Cancelled**. When completing, the doctor ticks the items used. They are deducted from the
department's stock (earliest expiry first) and become part of the history the forecasts learn from. The patient is then
invited to rate the visit. **Waiting time** is the time from the later of check-in and the booked start until the visit
begins.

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

### 3.7 Insights (hospital admin)
Headline figures (appointments, average wait versus the previous 30 days, no-show and cancellation rates, utilisation,
open alerts), weekly trend charts, a peak-hours heat map, per-department demand against forecast, per-doctor
utilisation, and stock use and waste. An optional **written weekly digest** summarises it in plain English.

## 4. Pages

| Route | Who | Purpose |
|---|---|---|
| `/` | Everyone | Search box, workspace shortcuts, hospitals in the network |
| `/search` | Everyone | Filter and sort doctors; tick to compare |
| `/compare` | Everyone | Side-by-side doctors or hospitals |
| `/doctors/{id}`, `/hospitals/{id}` | Everyone | Profiles with practices, stats and reviews |
| `/register-hospital` | Everyone | Hospital registration |
| `/Account/Login`, `/Account/Register`, `/Account/Manage/...` | Everyone | Sign in, register as patient, manage account |
| `/book/{affiliationId}` | Patient | Suggested and all free times, confirm booking |
| `/my/appointments` | Patient | Upcoming and history, reschedule, cancel |
| `/my/appointments/{id}/reschedule` | Patient, reception | Pick a new time |
| `/my/appointments/{id}/rate` | Patient | Rate doctor and hospital |
| `/my/profile` | Patient | Contact details, preferred time of day |
| `/doctor/queue` | Doctor | Today's visits: start, complete with items, no-show |
| `/doctor/schedule` | Doctor | Weekly diary across hospitals |
| `/doctor/availability` | Doctor | Weekly sessions, extra sessions, leave with impact preview |
| `/reception/today` | Receptionist, admin | Live board, check-in, no-show, cancel, "needs a new time" |
| `/reception/book` | Receptionist, admin | Find or register a patient, pick doctor and time |
| `/pharmacy/stock` | Pharmacist, admin | Stock by location, batches, transfers, use, wastage, counts, ledger |
| `/pharmacy/receive` | Pharmacist | Book a delivery into the central pharmacy |
| `/pharmacy/requests` | Pharmacist, admin | Approve or reject allocation requests; raise a new one |
| `/pharmacy/alerts` | Pharmacist, admin | Open alerts; acknowledge; re-check |
| `/pharmacy/forecast` | Pharmacist, admin | Forecast chart per department or item |
| `/admin/insights` | Hospital admin | Dashboards and the AI digest |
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
| Appointments | Appointment, AppointmentStatusHistory, Rating |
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
* Expired stock is never issued; stock never goes negative; two simultaneous issues cannot spend the same units.
* Staff and doctor accounts can be added only to an approved hospital.
* Every action checks the signed-in user's role and hospital.

## 8. AI features

| Feature | What it does | Technique |
|---|---|---|
| Demand forecasting | Predicts daily appointments per department and daily item use per department, 14 days ahead with a 95% range, refreshed about once a day | ML.NET singular spectrum analysis (SSA) competing with a day-of-week average; the better one on recent held-back days is used per series |
| Smart slot suggestions | Ranks free slots and explains each | Weighted score of soonness, preferred time of day, doctor rating, hospital rating, expected quietness and usual punctuality; at most two per doctor per day |
| Inventory alerts | Low stock, projected stock-out, expiry risk, unusual consumption, each with a suggested quantity | Threshold rules plus ML.NET spike detection |
| Operational insights | Peaks, waits, no-shows, utilisation, stock turnover and waste, forecast against actual | Aggregation of recent history |
| Weekly digest (optional) | Plain-English summary of the figures | Claude (`claude-opus-5-5`); sends only totals and rates, no names |

Measured accuracy on the demo data: appointment forecasts miss by about 28% on average on days that had visits
(MAPE). Stock-use forecasts miss by about 52%, which is expected because the daily numbers are small. See the viva guide for how these
figures are defined.

## 9. Configuration

All in `src/SmartHospital.Web/appsettings.json` (Development overrides in `appsettings.Development.json`).

| Setting | Meaning | Default |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | SQL Server connection | LocalDB `SmartHospital` |
| `Database:MigrateOnStartup` | Apply migrations at start | `true` in Development |
| `Seed:Demo` | Fill an empty database with demo data | `true` in Development |
| `Seed:TimeZoneId`, `Seed:DemoPassword` | Demo time zone and password | computer's zone, `Demo!Pass123` |
| `Bootstrap:PlatformAdminEmail/Password` | Create the first platform admin if none exists | empty |
| `Jobs:Forecasting` | Run the daily forecast job | `true` |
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
    SmartHospital.Domain/         entities and pure rules (no dependencies)         ~730 lines
    SmartHospital.Application/    use-case services, validation, interfaces           ~3,800 lines
    SmartHospital.Infrastructure/ database, Identity, live bus, job, demo seeder      ~1,300 lines
    SmartHospital.AI/             forecasting, spikes, slot ranking, insights, digest ~600 lines
    SmartHospital.Web/            Blazor pages and components, start-up               ~7,800 lines
  tests/
    SmartHospital.UnitTests/        54 tests
    SmartHospital.IntegrationTests/ 25 tests (real app, throwaway database)
```

Roughly 14,000 lines of application code plus tests. Details of how the layers fit together are in
[ARCHITECTURE.md](ARCHITECTURE.md).

## 11. Testing and verification

* **79 automated tests**, all passing: unit (slot engine, appointment and stock rules, alerts, forecasting, spike
  detection, slot ranking, digest privacy, Claude request handling, Blazor components) and integration (ten people
  booking one slot at the same moment, concurrent stock transfers, access isolation between hospitals, a full visit,
  stock-shortfall to approval, registration and approval gate).
* **Browser walkthrough** (done with a script, not kept in the repository): all pages loaded without errors, and the
  complete story (patient books, reception sees it live, pharmacist approves stock, doctor completes a visit, patient
  rates, leave impact, admin audit) ran with no console errors.

## 12. Limits and what is not built

* Email confirmation is off and no mail provider is connected; do not use real patient data.
* Live updates use an in-process bus, so run one server instance only.
* The written digest was tested against a local stand-in for the API, not the live service.
* The demo data is synthetic and purely weekly plus noise, so forecast accuracy on real data will differ.
* Not built from the original wish list: waitlist auto-fill, 24-hour reminders, cross-hospital transfer suggestions for
  near-expiry stock, a learned ranking model, a Dockerfile.
