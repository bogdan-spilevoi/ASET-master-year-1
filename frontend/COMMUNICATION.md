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
    Web -->|"2.1.2 POST /api/auth/me/verification-email with access cookie, browser marker and account ID"| Auth
    Browser -->|"2.2 Open Profile or return to its tab"| Web
    Web -->|"2.3 GET /api/auth/me with access cookie, browser marker and account ID"| Auth
    Browser -->|"2.3.1 Share one refresh for guarded navigation and protected HTTP requests"| Web
    Web -->|"2.3.2 POST /api/auth/refresh at startup or renewal with refresh cookie and browser marker"| Auth
    Auth -->|"2.3.3 Set both rotated HttpOnly cookies and return session metadata, or reject expired session"| Web
    Web -->|"2.3.4 Resume waiting requests or return to sign-in on rejection"| Browser
    Browser -->|"2.4 Sign out from Profile"| Web
    Web -->|"2.5 POST /api/auth/logout with refresh cookie and browser marker"| Auth
    Auth -->|"2.6 Revoke the session, expire both cookies and return 204"| Web
    Browser -->|"3.2 Choose a My listings filter on Profile"| Web
    Web -->|"3.3 GET /api/listings/mine with access cookie, browser marker, account ID and filters"| Listings
    Web -->|"3.3.1 PUT edited Open fields at expected revision"| Listings
    Web -->|"3.3.2 After owner confirms, POST withdraw for Open or DELETE private draft"| Listings
    Browser -->|"3.3.3 Owner opens an Open Lost report to view suggestions"| Web
    Web -->|"3.3.3.1 Check the owner suggestion version before a search and every 15 seconds while visible"| Listings
    Listings -->|"3.3.3.2 Return a suggestion version so the browser can signal new results without replacing the displayed page"| Web
    Web -->|"3.3.4 GET /api/listings/{id}/suggestions with owner authentication. Load more sends the returned cursor and appends results"| Listings
    Listings -->|"3.3.5 Return ranked reports, processing status or error. Pending triggers a bounded initial retry. An expired cursor offers Reload suggestions"| Web
    Web -->|"3.3.6 Fetch each suggested photo revision through its owner-authorized thumbnail URL"| Listings
    Browser -->|"3.4 Open draft card and GET owned draft, photo and analysis"| Web
    Browser -->|"3.5 Save partial fields with PATCH or confirm DELETE on profile"| Web
    Web -->|"3.6 Forward owner access cookie and browser headers to draft routes"| Listings
    Browser -->|"4. Select Lost or Found, create draft with a photo, then edit and publish as the owner"| Web
    Web -->|"4.1 Forward body, access cookie and browser headers"| Listings
    Browser -->|"4.2 After draft creation, POST traits and embedding"| Web
    Web -->|"4.3 Forward both owner requests for outbox delivery"| Listings
    Browser -->|"4.4 Poll analysis while the owner edits; stop on completion, read error or timeout"| Web
    Web -->|"4.5 Read status and Qwen suggestions from Listings"| Listings
    Browser -->|"4.6 Save partial edits anytime; publish reviewed values after both results or an analysis error or timeout"| Web
    Listings -->|"4.7 After successful Lost publication, Angular opens the report and loads suggestions via 3.3.4"| Web
    Browser -->|"5.1 Lost owner opens the suggested photo in a preview and requests a match. Found owner reviews it on their report"| Web
    Web -->|"5.2 Route owner-only match reads and writes with the access cookie, browser marker and account ID"| Listings
    Browser -->|"5.3 Lost owner confirms recovery after approval and physical handover"| Web
    Web -->|"5.4 Route confirmation and return the recovery status"| Listings
    Web -->|"5.5 While a pending or approved request is visible, check its decision status every five seconds when chat is closed"| Listings
    Browser -->|"5.6 Finder approval opens the app-wide Handover chat. Either owner can reopen it from the approved match"| Web
    Web -->|"5.7 While its tab is visible, the chat polls with an after ID even when minimized. Send text with a client message ID"| Listings
    Listings -->|"5.8 Return the message page, acknowledge the send, or return 409 so the panel closes"| Web
```

The owner-only Match requests panel uses the Listings decision API through Nginx. Matching and private photo routes remain internal. Each backend owns persistence and validation. Upstream HTTP errors reach Angular with their status, and the UI shows failures to the user. An unrecognized API route returns 404. Client-side page links resolve to the Angular entry point.

Public profile layout review: the badge and card layout use the existing public author, listing and thumbnail requests.

Runtime image review (2026-12-05). The Docker build updates the installed Alpine packages before copying the Angular bundle and Nginx configuration. Nginx serves the same assets and proxies the Auth and Listings routes shown above.

The board and report detail layout groups the existing category, location, photo and match actions. The responsive layout uses the same API routes, authentication and payloads shown above.

The active filter controls send the same board query parameters as the existing filters. Loading placeholders, result motion, match status badges and the report type toggle animation render from client state and make no extra requests.

The match preview reuses the already authorized thumbnail and calls the existing match-request endpoint only after the owner chooses **Request match**.

Opening an existing match request previews the other report through the public photo route. The modal uses the same owner-authorized decision actions.

The app renders the chat outside routed pages so navigation and minimizing preserve the draft and scroll position. The minimized button shows new replies. Signing out removes the panel, and recovery or invalidation closes it from any page.

On desktop and mobile, each chat bubble sizes to its message text independently of the sender and timestamp. Long text wraps and retains paragraph breaks. This layout uses the existing message payload.
