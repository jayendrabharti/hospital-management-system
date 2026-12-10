# Architecture

How SmartHospital is built, and where it differs from the first plan. For running it, see the [README](../README.md).

## Shape

```
Web ──► Application ◄── Infrastructure
            ▲ ▲              
            │ └──── AI ─────┘      (everything depends on Domain)
          Domain
```

* **Domain** has no dependencies. It holds the entities and the rules worth testing alone: `SlotEngine`,
  `AppointmentRules`, `StockMath` (first-expiry-first-out, days of cover, reorder quantity) and `AlertRules`.
* **Application** holds the use cases as services, plus the interfaces other layers implement (`IAppDbContext`,
  `IForecaster`, `ISlotRecommender`, `IInsightNarrator`, `IRealtimeBus`). Every service checks who is asking through
  `AccessGuard`, so access control does not depend on a page hiding a button.
* **Infrastructure** implements data access (EF Core, PostgreSQL), Identity, the live-update bus, the daily forecast job
  and the demo seeder.
* **AI** is ML.NET plus the optional Claude call.
* **Web** is Blazor Interactive Server with MudBlazor. Identity pages are static server-rendered forms.

Components never hold a database context open: each service call creates a short-lived one from a factory, because a
Blazor circuit lives far longer than a request.

## Roles and access

| Role | Scope |
|---|---|
| PlatformAdmin | Whole network: approve or suspend hospitals, item catalogue, network overview |
| HospitalAdmin | Own hospital: profile, departments, staff, doctors, stock levels, insights, audit trail |
| Receptionist | Own hospital: today's board, walk-in booking, check-in, no-show, reschedule |
| Pharmacist | Own hospital: stock, deliveries, allocation requests, alerts, forecast |
| Doctor | Own schedule at every hospital they work at; own queue; items used |
| Patient | Own appointments, ratings and profile |

Roles come from Identity. Staff are scoped to a hospital by a `StaffMembership` row, which `AccessGuard` checks on every
call, so a receptionist at one hospital cannot read another's board.

## Scheduling

Slots are **computed, not stored**: weekly sessions, plus extra sessions, minus leave, minus past times, minus slots
already full. A doctor is one record with an *affiliation* per hospital and department, which is what makes
availability visible across facilities. A doctor's sessions may not overlap across hospitals.

**Double booking is blocked by the database.** An appointment takes a seat number from 1 to the slot's capacity, and a
filtered unique index on `(affiliation, start, seat)` for seat-holding appointments rejects a second claim. On a
collision the service re-reads and tries the next free seat. A test books one slot from ten patients at once and checks
that exactly `capacity` succeed. Rescheduling retires the old appointment and creates the new one in a single save.

Appointments move Confirmed → CheckedIn → InProgress → Completed, or end as Cancelled, NoShow or Rescheduled. Waiting
time is measured from the later of check-in and the booked start to the start of the visit, and feeds the comparison
pages and the insights dashboard.

When leave or an ended session means an upcoming booking no longer fits, it is flagged, reception sees it, and the
patient is told with a suggested alternative.

**Fewer missed and empty places.** `ReminderService` sends one reminder about 24 hours ahead (claimed with a conditional
update so it cannot go twice). `WaitlistService` holds patients waiting for a doctor between two dates. Every change that
can free a place (cancel, reschedule, new session, extra session, leave withdrawn) calls `OfferOpeningsAsync`, which
offers each free place to one patient, longest waiting first, holding it from the rest of the waitlist for two hours. It
never books for anyone and never throws, so it cannot undo the change that triggered it. `ReminderJob` runs both
housekeeping steps every 10 minutes.

**Queue estimate.** `QueueRules.Position` (Domain) is a pure function over the doctor's list for the day: people ahead,
live delay (the latest visit to start, or anyone checked in and waiting past their time) or the clinic's 90-day typical
delay, and an expected time that is never in the past. The patient page follows the doctor's topic on the live bus.

Times are stored in UTC. Each hospital has an IANA time zone and sessions are written in local time.

## Inventory

Stock is held in batches with expiry dates at a central pharmacy and one location per department. Every change is an
immutable ledger line, issues go first-expiry-first-out, and a row version on each batch makes simultaneous issues retry
instead of spending the same units twice.

A department's **expected need** over the next seven days is the larger of two estimates: confirmed appointments times
the expected use per visit, and the consumption forecast. If usable stock falls short, the system raises an alert and
drafts a *Suggested* allocation request. Booking is never blocked by stock. A pharmacist approves a quantity, which
transfers stock in the same step, or rejects it. Both are written to the audit trail, including whether the suggestion
was accepted or overridden.

**Rebalancing** uses the same state as the stock check (one loader in `StockMonitor`, so need is computed one way).
`StockMath.ExpiryOutlook` walks batches in issue order to find units that will probably expire unused; the alert rules
use it too. `Rebalancer.Plan` (Domain) then matches givers to takers: expiring stock first, then the central pharmacy,
then plain surplus only for what the centre cannot cover. Moves happen only when a pharmacist presses Transfer.

## AI

| Feature | How it works |
|---|---|
| Demand forecasting | Daily series per department (appointments) and per department and item (consumption), 14 days ahead with a 95% range. ML.NET singular spectrum analysis and a day-of-week average compete on held-back days for each series. |
| Smart slot suggestions | A weighted score with weights in configuration: soonness, preferred time of day, doctor rating, hospital rating, expected load and the session's usual punctuality. Every suggestion lists its reasons. |
| Inventory alerts | Thresholds for low stock, projected stock-out and expiry risk, plus ML.NET spike detection for unusual consumption. Each carries a suggested quantity. |
| Operational insights | Peak-hours heatmap, weekly waiting, no-show and cancellation trends, doctor utilisation, stock use and waste. |
| Bottlenecks | `BottleneckDetector` (AI project) applies explainable thresholds to the next 14 days' capacity, the last 30 days' trends and open stock alerts. Findings that name a doctor are flagged and stay out of the digest. |
| Weekly digest (optional) | Aggregated, anonymised figures go to Claude (`claude-opus-5-5`, medium effort, with server-side fallback on a refusal). Output is labelled AI-generated and rendered as encoded text. |

Nothing clinical is automated. Every AI output is a suggestion, and acceptances and overrides are audited.

## Where this differs from the first plan

* **Expected stock need takes the larger of two estimates instead of adding them.** The plan said appointments times
  usage *plus* forecast. The consumption forecast already contains the use that bookings cause, so adding both counts the
  same ointment twice.
* **ML.NET SSA does not always forecast.** Measured over four rolling two-week windows on all 88 demo series, the plain
  day-of-week average beat every SSA setting tried (total error 16% against 20% for appointments, 38% against 49% for
  consumption). Each series therefore uses whichever model did better on held-back days. SSA wins on 12 of 88 demo
  series, and a test confirms it is chosen for a steadily growing series. The demo data is purely weekly plus noise,
  which favours the simple average. Real data with trends may shift the balance.
* **The reported backtest error covers the whole procedure,** including the choice of model, on days it never saw.
* **Staff and doctor accounts need an approved hospital.** Registration is open to anyone, so an unapproved hospital must
  not be able to create accounts for other people's email addresses.
* **Allocation statuses:** Suggested, Pending, Fulfilled, PartiallyApproved and Rejected. An approval moves the stock
  immediately, so there is no separate Approved state.
* **Rating averages** are recomputed from the ratings table in single statements just after the rating is saved. This
  cannot drift, and it avoids a deadlock that putting both in one transaction invites.
* **Added beyond the plan:** a forecast-versus-actual overlay on the forecast chart, doctor leave impact preview, a
  role-based workspace on the home page, the audit trail pages, day-before reminders, the waitlist, the patient's queue
  estimate, rebalancing between departments, and bottleneck detection.
* **Waitlist offers are not reservations.** Holding a seat for a patient who may not answer would leave it empty, which
  is the waste the waitlist exists to prevent. An offer is held only against other waitlisted patients, for two hours.

## Known limits

* Overlap checks between a doctor's hospitals compare local clock times, which assumes they work in one region.
* Search shows up to 200 doctors.
* The seeder creates about 33,000 appointments, so the first start takes about a minute.
* Walk-in patients are matched by exact phone or email, or by name among patients the hospital already knows.
* "Today" for search and suggestions starts from the UTC date minus one day, so hospitals west of UTC keep their evening
  slots; past times are filtered by the slot engine. (An earlier version started at the UTC date and lost them.)
