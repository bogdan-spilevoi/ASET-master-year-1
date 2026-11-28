# Web communication

```mermaid
flowchart LR
    Browser["Browser · Angular"]
    Web["smartlost-web · Nginx"]
    Auth["auth-service:80"]
    Listings["listings-service:80"]
    Browser -->|"1. Load SPA, assets and client routes"| Web
    Browser -->|"2. Submit registration or login"| Web
    Web -->|"2.1 Forward /api/auth requests"| Auth
    Browser -->|"3. Browse, filter or open a report"| Web
    Browser -->|"3.0 Load campus-map.json"| Web
    Browser -->|"3.0.2 Request a one-time position for an editable map without a pin"| Device["Browser geolocation permission"]
    Browser -->|"3.0.1 Fetch visible map tiles"| Tiles["OpenStreetMap tile provider"]
    Web -->|"3.1 Read categories and listings with optional centre and radius"| Listings
    Browser -->|"3.1.1 Load visible report thumbnails, then the full photo on the detail route"| Web
    Web -->|"3.1.2 GET /api/listings/{id}/photo with preview=true for cards"| Listings
    Browser -->|"3.1.3 Use authorId from report details to load the byline"| Web
    Web -->|"3.1.4 GET /api/auth/authors/{id} for username and confirmation flag"| Auth
    Browser -->|"3.1.5 Follow author link to /profile/:id"| Web
    Web -->|"3.1.6 Request public account and confirmation flag"| Auth
    Web -->|"3.1.7 Page Open listings with authorId"| Listings
    Browser -->|"2.1.1 Select Verify email on own profile"| Web
    Web -->|"2.1.2 POST /api/auth/me/verification-email with JWT"| Auth
    Browser -->|"2.2 Open Profile or return to its tab"| Web
    Web -->|"2.3 GET /api/auth/me with JWT"| Auth
    Browser -->|"2.3.1 Share one refresh for guarded navigation and protected HTTP requests"| Web
    Web -->|"2.3.2 POST /api/auth/refresh with current refresh token"| Auth
    Auth -->|"2.3.3 Return rotated credentials or reject expired session"| Web
    Web -->|"2.3.4 Resume waiting requests or return to sign-in on rejection"| Browser
    Browser -->|"2.4 Sign out from Profile"| Web
    Web -->|"2.5 POST /api/auth/logout with refresh token"| Auth
    Browser -->|"3.2 Choose a My listings filter on Profile"| Web
    Web -->|"3.3 GET /api/listings/mine with JWT, filters, revisions and pagination"| Listings
    Web -->|"3.3.1 PUT edited Open fields at expected revision"| Listings
    Web -->|"3.3.2 After owner confirms, POST withdraw for Open or DELETE private draft"| Listings
    Browser -->|"3.4 Open draft card and GET owned draft, photo and analysis"| Web
    Browser -->|"3.5 Save partial fields with PATCH or confirm DELETE on profile"| Web
    Web -->|"3.6 Forward owner JWT to draft routes"| Listings
    Browser -->|"4. Create draft with photo, edit and publish with JWT"| Web
    Web -->|"4.1 Forward body and Authorization header"| Listings
    Browser -->|"4.2 After draft creation, POST traits and embedding"| Web
    Web -->|"4.3 Forward both owner requests for outbox delivery"| Listings
    Browser -->|"4.4 Poll analysis while the owner edits; stop on completion, read error or timeout"| Web
    Web -->|"4.5 Read status and Qwen suggestions from Listings"| Listings
    Browser -->|"4.6 Save partial edits anytime; publish reviewed values after both results or an analysis error or timeout"| Web
```

Nginx also routes the public Listings decision API. Matching and private photo routes remain internal. Each backend owns persistence and validation. Upstream HTTP errors reach Angular with their status, and the UI shows failures to the user. An unrecognized API route returns 404. Client-side page links resolve to the Angular entry point.

Public profile layout review: the badge and card layout use the existing public author, listing and thumbnail requests.
