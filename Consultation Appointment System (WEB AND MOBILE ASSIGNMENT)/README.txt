===============================================================================
 ExpertLink - Consultant Service System
 BMIT2023 Web and Mobile Systems - Assignment (Consultation Appointment System)
===============================================================================

 Team members (Programme / Tutorial group: ____________________)
   Member A : ______________________________  Student ID: ______________
   Member B : ______________________________  Student ID: ______________
   Member C : ______________________________  Student ID: ______________
   Member D : ______________________________  Student ID: ______________

 Technology : .NET 10, ASP.NET Core MVC, C#, Entity Framework Core 10
              (code-first, data annotations only), SQL Server Express LocalDB
              (file-based ExpertLinkDb.mdf), SignalR, jQuery, Bootstrap 5.3
 Roles      : Admin, Consultant, Client


-------------------------------------------------------------------------------
 1. HOW TO RUN
-------------------------------------------------------------------------------
 1. Unzip the folder and open
       "Consultation Appointment System (WEB AND MOBILE ASSIGNMENT).slnx"
    in Visual Studio 2026.
 2. Build the solution (NuGet packages are restored automatically).
 3. Press F5 (https profile).
    - The database file ExpertLinkDb.mdf is included in the project folder and
      is attached automatically through LocalDB.
    - Pending migrations are applied automatically when the app starts.
      (Manual alternative: Tools > NuGet Package Manager > Package Manager
       Console > Update-Database)
 4. An internet connection is needed for: Stripe payment, maps, face
    detection, Google Fonts / icons and the CDN libraries listed in section 7.

 To start again with a fresh database: stop the app, run "Drop-Database" and
 then "Update-Database" in the Package Manager Console, and start the app.
 The sample data (Data/DbSeeder.cs) is inserted automatically on first start.


-------------------------------------------------------------------------------
 2. LOGIN CREDENTIALS
-------------------------------------------------------------------------------
 Role        Email                          Password      Notes
 ----------  -----------------------------  ------------  ---------------------
 Admin       admin@expertlink.com           Admin@123     main admin
 Admin       aisyah.admin@expertlink.com    Admin@123
 Consultant  consultant@expertlink.com      Consult@123   Tan Wei Ming (main
                                                          demo, Legal Advice)
 Consultant  priya@expertlink.com           Consult@123   Financial Planning
 Consultant  jason@expertlink.com           Consult@123   Career Coaching
 Consultant  farah@expertlink.com           Consult@123   Mental Wellness
 Consultant  ahmad@expertlink.com           Consult@123   Business Consulting
 Consultant  meiling@expertlink.com         Consult@123   IT & Tech Consulting
 Consultant  rajesh@expertlink.com          Consult@123   Education Counselling
 Consultant  sitihajar@expertlink.com       Consult@123   Financial Planning
 Consultant  kevin@expertlink.com           Consult@123   PENDING approval
                                                          + photo check
 Client      client@expertlink.com          Client@123    Lee Jia Hui (main
                                                          demo client)
 Client      hafiz@example.com              Client@123
 Client      kavitha@example.com            Client@123
 Client      ckng@example.com               Client@123
 Client      aina@example.com               Client@123
 Client      daniel@example.com             Client@123
 Client      amirul@example.com             Client@123
 Client      unverified@example.com         Client@123    e-mail NOT verified
                                                          (shows "resend" link)

 Stripe test card : 4242 4242 4242 4242, any future expiry (e.g. 12/30),
                    any CVC, any name / postcode  (test mode - no real money)
 Voucher codes    : WELCOME10 (10% off, max RM 30), SAVE20 (RM 20 off, min
                    spend RM 150), MERDEKA25 (25% off, max RM 50, limited uses)
                    NEWYEAR15 = not started yet, OLDPROMO = expired (for testing
                    the validation messages)


-------------------------------------------------------------------------------
 3. CONFIGURATION (appsettings.json / appsettings.Local.json)
-------------------------------------------------------------------------------
 * Stripe (the only payment method): a Stripe TEST secret key (sk_test_...)
   is required in "Stripe:SecretKey". The key is in appsettings.Local.json.
   If the key is removed, the payment page shows "Online payment is not
   available".
 * E-mail: if "Smtp" User / Pass are empty, every e-mail (verification,
   password reset, receipts, reminders, calendar invites, warnings) is saved
   as an .html file in the "MailDrop" folder instead of being sent, and
   verification / reset links are also shown on screen as a "Demo link".
 * Company details printed on the official receipt: "Company" section.


-------------------------------------------------------------------------------
 4. HOW TO TEST THE MAIN FEATURES
-------------------------------------------------------------------------------
 Booking and payment (client)
   Log in as client@expertlink.com > Find a Consultant > open a consultant >
   Book > pick a date, time slot and 1 or 2 back-to-back sessions > Pay >
   apply a voucher from "Available vouchers" > Pay with Stripe (test card) >
   official e-receipt. The consultant then confirms it from their dashboard.

 Pay & Consult Now (instant session)
   1. As a consultant: Services > edit a service > tick "Offer as Pay &
      Consult Now" (Online must be on; instant services may be 15-240 min).
   2. Consultant dashboard > "Take instant sessions" > turn ON.
   3. As a client: open that consultant's profile > "Pay & Consult Now" > pay.
      The online session starts immediately; the consultant has 10 minutes
      to press Join. Cancelling before the consultant joins = full refund.

 No-show handling and session reports
   If the consultant does not join an online session within the grace period,
   the client can report a no-show on the appointment page: full refund plus
   a no-show strike (2 strikes = warning, 3 strikes = flagged for admin).
   "Report a problem" creates a report (e.g. RPT-00012) that the admin
   handles in Admin > Session Reports (warn, reset strikes, deactivate).

 QR check-in (in-person session)
   Client opens TODAY's confirmed appointment and shows the QR e-ticket; the
   consultant uses Check-In Scanner (webcam, or "Scan from Image").

 Real-time chat and notifications
   Open the same appointment as the client and the consultant in two
   different browsers (e.g. Chrome and Edge, or a normal + incognito window).

 Security
   Wrong password 3 times = account locked for 5 minutes (admin can unlock
   it); a captcha appears after a failed attempt. Registration requires a
   verified e-mail. Consultants must upload a profile photo (face check in
   the browser + photo verification by the admin before approval).

 Admin
   Dashboard (charts), Users (approve consultants, verify photos, unlock,
   deactivate), Categories (CSV import, batch actions), Appointments (CSV
   export), Reviews, Vouchers, Reports and Consultant Reports (PDF), Session
   Reports, Audit Log.

 Mobile
   Open the site on a phone (or browser dev tools > phone size): bottom tab
   bar, drawer menu, and "Install app" (Progressive Web App). Installing
   needs HTTPS (localhost on a PC, or a dev tunnel URL on a phone).


-------------------------------------------------------------------------------
 5. SYSTEM MODULES OUTLINE
-------------------------------------------------------------------------------
 [*] = additional feature

 MEMBER A - Security & User Maintenance
   Security
     - Login / logout (manual cookie authentication, role-based authorization)
     - Client registration and consultant application (profile photo required,
       years of experience 1-60, "Others" specialty with own text)
     - Profile maintenance, change password, forgot / reset password
     - [*] Self-written SVG captcha (register, forgot password, failed login)
     - [*] Temporary login blocking after 3 failed attempts (5 minutes)
     - [*] E-mail verification with token link (24 h expiry)
     - [*] Password reset with token link (30 min expiry)
     - [*] Show / hide password (eye button) on every password field
     - [*] Webcam photo capture + photo editor (zoom, pan, rotate, flip, B&W)
     - [*] Face detection on profile photos (face-api.js): required for
           consultants, warning for clients
     - [*] Photo kept when the registration form reloads with errors
     - [*] Light / dark theme preference (saved to database + cookie)
     - [*] Audit log: logins, failed / blocked logins, account changes,
           bookings, payments, reports; search, filter, paging, CSV export
   User Maintenance (Admin)
     - List users with AJAX search / filter / sort / paging
     - View, activate / deactivate, unlock, create admin / client accounts
     - Approve / reject consultant applications
     - [*] Profile photo verification (approve / reject with reason; a new
           photo goes back to "Pending")

 MEMBER B - Category, Consultant Profile & Directory
   Category Maintenance (Admin)
     - Create / edit / delete / activate categories, remote name validation
     - [*] Batch delete and batch activate / deactivate (checkbox selection)
     - [*] Batch insert from CSV file with drag & drop and preview
   Consultant Profile & Service Maintenance (Consultant)
     - Edit professional profile (title, bio, qualification, specialty)
     - Service CRUD: duration (60-240 min, 15-min steps), fee, online /
       in-person, "Pay & Consult Now" option (instant services 15-240 min)
     - [*] Multiple certificate photos with drag & drop and preview
     - [*] Maps: office location picker (Leaflet + OpenStreetMap, address
           search, current location); moving the pin fills in the address
           automatically (server-side reverse geocoding, Malaysia only)
   Consultant Directory (Public / Client)
     - Browse consultants: profile, services, reviews, weekly hours, map
     - [*] AJAX search, filter (specialty, mode, max fee), sort and paging
     - [*] Map view with consultant photo pins, popup card and "Near me"
     - [*] Favourite consultants (heart button, "My Favourites" page)
   Mobile App
     - [*] Installable Progressive Web App (manifest, icons, service worker,
           offline page, install banner / iPhone guide)
     - [*] Mobile-first layout: role-based bottom tab bar, drawer menu,
           bottom-sheet dialogs, swipeable cards, sticky "Book" bar

 MEMBER C - Scheduling & Booking
   Availability Maintenance (Consultant)
     - Weekly schedule with several time ranges per day (min. 3 hours each)
       [*] batch insert / update / delete rows, quick-fill presets
     - [*] Buffer time between bookings (0 / 5 / 10 / 15 / 30 / 60 min,
           applies to new bookings only)
     - Time off for a whole day or an exact time range, with a warning that
       lists affected confirmed bookings
   Booking (Client)
     - [*] Interactive calendar + time-slot picker (AJAX, free-slot count)
     - Book a service (mode, concern), clash prevention for consultant and
       client, 2-hour lead time
     - [*] Up to 2 sessions back-to-back in one booking and one payment
     - [*] Pay & Consult Now: pay and start an online session immediately
     - Reschedule (>= 24 h before, max 2 times) and cancel with refund policy
     - [*] Unpaid bookings auto-cancelled after 30 minutes (slot released)
   Appointment History
     - Tabs: upcoming / awaiting confirmation / past / cancelled, search,
       paging
     - [*] QR code e-ticket
     - [*] Add to Calendar (.ics download or Google Calendar) and updated
           calendar invites e-mailed on confirm / reschedule / cancel
     - [*] Automatic e-mail reminders 24 h and 1 h before a session
           (background service)

 MEMBER D - Appointment Processing, Payment, Reviews & Reports
   Appointment Processing (Consultant)
     - Confirm (with meeting link), reject with refund, complete with notes,
       mark no-show
     - [*] QR check-in by scanning the client's e-ticket with the webcam
     - [*] No-show handling: join tracking, client no-show report, automatic
           refund, strikes (2 = warning, 3 = flagged for admin)
   Payment (Client)
     - [*] Stripe Checkout (test mode), payment verified with the Stripe API,
           automatic Stripe refunds
     - [*] Official e-receipt (A4 printable / PDF, amount in words, e-mailed)
   Vouchers
     - Admin voucher maintenance (% or fixed discount, max cap, min spend,
       start / end date, usage limits, status)
     - [*] "Available vouchers" on the payment page with one-tap Apply
   Reviews and Reports
     - Client reviews (1-5 stars), consultant replies, admin moderation
     - [*] Session reports ("Report a problem", RPT-00000 references, admin
           Session Reports page with search and filters)
     - [*] Admin dashboard charts (Chart.js) and CSV export
     - [*] PDF reports (QuestPDF): business summary, consultant performance,
           admin Consultant Reports page with PDF download
   Communication
     - [*] Real-time chat per appointment (SignalR) with typing indicator
     - [*] Real-time notifications (SignalR push, toast, sound, bell badge)


-------------------------------------------------------------------------------
 6. PROJECT STRUCTURE
-------------------------------------------------------------------------------
 Controllers/   Home, Account, Admin, Category, Consultants (public directory),
                Consultant (self-service), Booking, Appointment, Voucher,
                Favourites, Notification, Map (map tiles / address lookup)
 Data/          AppDbContext (code-first), DbSeeder (sample data)
 Models/        Entity classes with data annotations: User (TPH: Admin,
                Client, Consultant), Category, Service, Availability, TimeOff,
                Appointment, Payment, Review, ChatMessage, CertificatePhoto,
                Notification, UserToken, AuditLog, Voucher, Favourite,
                SessionReport; ValidationAttributes; PagedList
 Models/ViewModels/  View models with validation attributes
 Services/      Helper, EmailService, SlotService, NotificationService,
                CaptchaService, StripeService, ReportService (PDF),
                AuditService, VoucherService, ReminderService (background),
                CalendarService (.ics), ConductService (no-show strikes),
                FavouriteService
 Hubs/          AppHub (SignalR chat + notifications)
 Migrations/    EF Core migrations
 Views/         Razor views per controller + Shared partials
 wwwroot/       css, js, images, icons, manifest.json, sw.js (PWA),
                uploads/ (photos uploaded at runtime)


-------------------------------------------------------------------------------
 7. LIBRARIES
-------------------------------------------------------------------------------
 NuGet : Microsoft.EntityFrameworkCore.SqlServer, Microsoft.EntityFrameworkCore
         .Tools, SixLabors.ImageSharp (photo resize), Stripe.net (payments),
         QuestPDF (PDF reports, Community licence)
 Local : Bootstrap 5.3, jQuery, jQuery Validation + Unobtrusive
 CDN   : Bootstrap Icons, Google Fonts, SignalR JS client, Chart.js, Leaflet
         (OpenStreetMap), qrcodejs, html5-qrcode, face-api.js
 Self-written (no library): captcha, photo editor, paging, slot calendar,
         custom validation attributes, CSV import, .ics calendar files,
         notification sound (Web Audio API), service worker
===============================================================================
