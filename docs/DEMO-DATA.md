# Demo data

Everything in the demo is **invented**. Hospital names, doctor and patient names (generated with the Bogus library),
phone numbers (`555-xxxx`) and email addresses (`@demo.local`) are fictional. No real person or patient data is used.

## How and when it is created

* The seeder is `src/SmartHospital.Infrastructure/Seeding/DemoSeeder.cs` (content tables in `DemoData.cs`).
* It runs at start-up only when **both** are true: `Seed:Demo` is `true` (set in `appsettings.Development.json`) and the
  database has **no hospitals**. It never overwrites existing data and never runs outside Development unless you turn
  the setting on.
* It is repeatable: the random generators use a fixed seed (`20260115`), so names, schedules and stock levels come out
  the same each time. **Dates are not fixed.** Everything is placed relative to the day the data is created: 182 days
  of history and 14 days ahead.
* The hospitals' time zone is your computer's own time zone (stored as an IANA name, for example `Asia/Calcutta`).
  Override with the setting `Seed:TimeZoneId`. Change the shared password with `Seed:DemoPassword`.
* To recreate it, see [RUN-AND-STOP.md](RUN-AND-STOP.md), "Reset the demo data".

## What you get (counts from a real run)

| Item | Count |
|---|---|
| Hospitals | 5 (4 approved, 1 waiting for approval) |
| Departments | 24 (6 in each approved hospital) |
| Doctors | 20 |
| Doctor-at-hospital links (affiliations) | 28 |
| Weekly sessions | 200 |
| Patients | 900 (one of them is the demo patient) |
| Appointments | about 40,000: about 33,000 completed, about 3,200 cancelled, about 2,800 no-shows, about 1,400 upcoming |
| Ratings | about 7,300 |
| Items in the catalogue | 12 |
| Department stock rules (min/par levels) | 64 |
| Stock batches on the shelves | 162 |
| Stock ledger lines | about 7,500 |
| Forecast rows | 1,232 (88 series x 14 days) |
| Open stock alerts (all hospitals) | about 12 |
| Allocation requests | 4 |

Appointments run from about 6 months ago to 2 weeks ahead. Numbers vary slightly from run to run because some choices
use the clock (for example who is "checked in" around the current time).

## Sign-in accounts

Password for all: `Demo!Pass123`

| Email | Name | Role and scope |
|---|---|---|
| `platform@demo.local` | Morgan Blake | Platform admin, whole network |
| `admin@demo.local` | Alex Morgan | Hospital admin, Riverside General |
| `reception@demo.local` | Riley Shaw | Receptionist, Riverside General |
| `pharmacy@demo.local` | Casey Nolan | Pharmacist, Riverside General |
| `doctor@demo.local` | Dr. Sam Carter | Dermatologist at Riverside General and Lakeview Medical Centre |
| `patient@demo.local` | Jordan Lee | Patient, prefers mornings, phone 555-0200 |

Only the six accounts above can sign in. The other 19 doctors and the 899 other patients exist as records only.

## Hospitals

| Hospital | City | Status | Typical lateness | Quality level* | Resulting rating |
|---|---|---|---|---|---|
| Riverside General Hospital | Riverton | Approved | 9 min | 4.4 | about 4.4 |
| Lakeview Medical Centre | Riverton | Approved | 16 min | 4.0 | about 3.8 |
| Hillcrest Care Hospital | Brookfield | Approved | 5 min | 4.6 | about 4.6 |
| Meadowbrook Clinic | Brookfield | Approved | 22 min | 3.7 | about 3.2 |
| Northgate Community Hospital | Riverton | **Pending** | none | none | none |

\*"Quality level" is the average the generator aims at when creating star ratings. Ratings are lowered a little when a
visit had a long wait. The lateness figure is how many minutes late sessions typically start, which is what makes the
hospitals' waiting times different on the comparison page.

Northgate exists so the platform admin has something to approve. It has no staff yet, and it cannot add staff or doctors
until approved.

Each approved hospital has these departments: General Medicine, Dermatology, Orthopaedics, Paediatrics, Cardiology, ENT.
Each has a central pharmacy and one stock location per department.

## Doctors

Eight doctors work at **two** hospitals (this shows "availability across facilities"). Twelve work at one. Every
department has at least one doctor, and Riverside has a second General Medicine and Dermatology doctor, Lakeview a second
General Medicine and Orthopaedics doctor.

| Doctor | Speciality | Works at |
|---|---|---|
| **Dr. Sam Carter** (demo login) | Dermatology | Riverside, Lakeview |
| Dr. Johnson Upton | General Medicine | Riverside, Lakeview |
| Dr. Rogelio Thiel | Orthopaedics | Riverside, Lakeview |
| Dr. Brain Collins | Cardiology | Riverside, Hillcrest |
| Dr. Marco Romaguera | General Medicine | Hillcrest, Meadowbrook |
| Dr. Cristobal Mraz | Paediatrics | Hillcrest, Meadowbrook |
| Dr. Kaylah VonRueden | ENT | Lakeview, Meadowbrook |
| Dr. Bryana Becker | Cardiology | Lakeview, Meadowbrook |
| Dr. Martin Willms | General Medicine | Riverside |
| Dr. Barry Prosacco | Dermatology | Riverside |
| Dr. Jaunita Durgan | Paediatrics | Riverside |
| Dr. Violette Olson | ENT | Riverside |
| Dr. Merlin Windler | General Medicine | Lakeview |
| Dr. Reba Rowe | Paediatrics | Lakeview |
| Dr. Darrell Schneider | Orthopaedics | Lakeview |
| Dr. Colleen Luettgen | Dermatology | Hillcrest |
| Dr. Tressa Reichert | Orthopaedics | Hillcrest |
| Dr. Mohammad Graham | ENT | Hillcrest |
| Dr. Wava DuBuque | Dermatology | Meadowbrook |
| Dr. Leonel Abshire | Orthopaedics | Meadowbrook |

Names are generated from a fixed seed so they stay the same between resets. Experience, fees and star ratings differ
a little per run.

**Slots:** General Medicine 15 minutes, Cardiology 30 minutes, everything else 20 minutes. One patient per slot, except
the single-hospital General Medicine doctors, who see **two** per slot (this exercises the capacity feature).
**Fees:** each department has a base fee (General Medicine 30, Dermatology 45, Orthopaedics 55, Paediatrics 40,
Cardiology 70, ENT 40) multiplied by a random factor between 0.85 and 1.30 and rounded to a multiple of 5. The currency
symbol comes from `Display:CurrencySymbol` (default `$`).

## Weekly schedules

Sessions never overlap for a doctor who works at two hospitals.

| Doctor type | Mornings 09:00-13:00 | Afternoons 14:00-18:00 |
|---|---|---|
| Two-hospital doctor, first hospital | Mon, Wed, Fri, Sat | Tue, Thu |
| Two-hospital doctor, second hospital | Tue, Thu | Mon, Wed, Fri |
| One-hospital doctor | Mon to Fri (also Sat for General Medicine and Paediatrics) | Mon, Wed, Thu, Fri |

Nobody works Sundays. So that the demo always has a clinic to show, if today is a day off for Dr. Sam Carter the seeder
adds a one-off **extra session** for him today at Riverside.

## How appointments are generated

For every doctor, for every day, every slot the schedule offers gets an occupancy chance:

```
chance = 0.46
       x department popularity   (General Medicine 1.20, Dermatology 1.10, Paediatrics 1.05, Orthopaedics 1.00, ENT 0.85, Cardiology 0.80)
       x weekday factor          (Mon 1.28, Tue 1.05, Wed 0.95, Thu 0.92, Fri 1.12, Sat 0.78)
       x hour factor             (10:00 and 11:00 busiest at 1.35 and 1.30, early afternoon quietest)
       x hospital quality / 4.2
       x a slight upward trend over six months
```

capped at 93 percent. For future days the chance fades the further ahead you look. This builds in the patterns the AI
features are meant to find: busy Mondays, busy late mornings, closed Sundays.

Status of each past booking: about 7 percent no-show, about 8 percent cancelled, the rest completed with realistic times
(arrival, start, finish). A visit starts late by the hospital's typical lateness (more at busy hours), which produces the
waiting times shown on the comparison page and the insights dashboard. A patient is never given two visits on the
same day. Bookings that start between 45 minutes ago and 30 minutes ahead are shown as **checked in**, so the reception board and doctor queue are
not empty during a demo.

About a fifth of completed visits have a rating and a bit under half of those a comment, taken from short invented
phrases.

## Items and how much a visit uses

12 catalogue items: 8 ointments or creams (Mupirocin, Hydrocortisone, Betamethasone, Clotrimazole, Silver sulfadiazine,
Diclofenac gel, Zinc oxide, Fusidic acid), Paracetamol tablets, Amoxicillin syrup, Lidocaine injection and Sterile
gauze.

Average units used per visit, per department (this is each department's "use per appointment" stock rule):

| Department | Items (units per visit) |
|---|---|
| General Medicine | Paracetamol 0.70, Mupirocin 0.12, Gauze 0.20 |
| Dermatology | Hydrocortisone 0.45, Mupirocin 0.35, Clotrimazole 0.30, Betamethasone 0.25 |
| Orthopaedics | Diclofenac gel 0.50, Gauze 0.45, Lidocaine 0.20 |
| Paediatrics | Zinc oxide 0.30, Amoxicillin 0.25, Silver sulfadiazine 0.08 |
| Cardiology | Gauze 0.12 |
| ENT | Fusidic acid 0.28, Amoxicillin 0.18 |

Six months of consumption history is created from the completed visits (one ledger line per department, item and day).
From that history each stock rule gets: **minimum** = about 4 days of use plus 2, **par** = about 16 days of use plus 8,
lead time 3 days.

## Planted scenarios (what the demo shows on purpose)

These are set up at Riverside General so the AI features have a story. They exist right after seeding. Doing the demo
changes them (for example approving a request).

| Scenario | Where to see it |
|---|---|
| **Dermatology is running short of ointment.** Hydrocortisone is far below minimum (about a third of it) and Mupirocin is just above it, while the next week's expected need is higher than stock. | Pharmacy: Alerts (low stock, projected stock-out). Allocation requests: two **System suggestion** cards with a draft quantity. |
| **Unusual consumption.** Mupirocin use in Dermatology jumped to about 30 units on one day 3 days ago, against a typical 6 or 7. | Pharmacy: Alerts, "Unusual consumption". |
| **Expiry risk.** A 160-unit batch of Clotrimazole in the central pharmacy expires in 18 days and most of it will not be used in time. | Pharmacy: Alerts, "Expiry risk". |
| **Excess near expiry elsewhere.** Lakeview Paediatrics holds a 90-unit Zinc oxide batch expiring in 12 days. | Visible when signed in at Lakeview (not by demo login). |
| **Expired stock.** Hillcrest Dermatology has a 6-unit Betamethasone batch already past expiry. | Not by demo login. |
| **Out of stock.** Meadowbrook Orthopaedics has no Diclofenac gel. | Not by demo login. |
| **A manual request waiting.** Riverside Paediatrics asked for 10 Silver sulfadiazine for a weekend clinic. | Pharmacy: Allocation requests, "Staff request". |
| **A hospital awaiting approval.** Northgate Community Hospital. | Platform admin: Hospital approvals. |
| **A patient with history.** Jordan Lee has past visits with Dr. Sam Carter (some unrated) and one upcoming visit. | Patient: My appointments, History tab, "Rate visit". |
| **A doctor with a busy day.** Dr. Sam Carter has today's visits, some already checked in. | Doctor: Today's queue. |
| **Expiring stock in the wrong department.** Riverside General Medicine holds an extra 60 Mupirocin expiring in 10 days, far more than it will use by then, while Dermatology is short. | Pharmacy: Allocation requests, "Even out stock between departments". |
| **A waitlist.** Three patients are waiting for Dr. Sam Carter at Riverside from tomorrow for the next 5 to 7 days. When a place opens in those dates (a cancellation, an extra session) the longest-waiting patients are offered free times, shown under "Last offered". | Reception: Today's board, "Waitlist". |

Only Riverside has staff logins, so the three scenarios marked "not by demo login" can be seen only by looking in the
database; there is no screen for them without a staff account at those hospitals.

## Forecasts and alerts after seeding

Reminders: the reminder job sends one about a day before each confirmed visit. Only the demo patient has an account, so
only Jordan Lee's reminders show in an inbox; the others are just marked as sent.

When seeding finishes the app runs the forecast job once. That produces forecasts for 88 series (24 departments'
appointment demand plus 64 department-item consumption series), picks a model for each, evaluates every stock rule and
creates the alerts and system suggestions above. After that the job refreshes itself about once a day while the app is
running.

## Customising the data

| To change | How |
|---|---|
| Hospitals, departments, items, usage, comments | Edit `DemoData.cs` |
| Number of patients, history length, schedules, fill rates, planted scenarios | Edit `DemoSeeder.cs` (constants at the top) |
| Time zone of the demo hospitals | Set `Seed:TimeZoneId`, for example `"Asia/Kolkata"` |
| Shared demo password | Set `Seed:DemoPassword` |
| Turn the demo data off | Set `Seed:Demo` to `false`, then create the first administrator with `Bootstrap:PlatformAdminEmail` and `Bootstrap:PlatformAdminPassword` |

After editing the seeder, reset the database to see the change.
