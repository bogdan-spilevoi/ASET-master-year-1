# SmartLost web

The Angular application provides the campus report board, type/category filters, listing details, registration, sign-in and a form to upload a JPEG/PNG draft and publish it. The editor heading shows whether the item is Lost or Found throughout creation and when reopening a draft. The editor suggests the Qwen object type as the category and its broader class when available. The Category dropdown shows the full catalog even when a Qwen suggestion is selected. Choose another entry or select **Enter a category…** to edit the suggested name or type a new one. An empty catalog and empty suggestions open the text field directly. Reopening a saved draft restores the owner’s choice. Drafts keep the choice private. Publishing makes a new name available to everyone. Use **Save draft and return to profile** to keep partial edits before leaving the editor.

The item board groups its filters above the photo cards. Report details place the photo and map beside the item information and owner actions on wider screens. The layout stacks on smaller screens. Applied filters can be removed from the board, and match cards show a badge as their status changes. Browsers with reduced motion enabled skip the decorative animations.

On **Report an item**, choose **Lost** or **Found** with the **Report type** toggle before creating a draft. New reports start on **Lost**. The selected highlight slides between the options and switches instantly when reduced motion is enabled.

Signed-in users open **Profile** at `/profile` to see their username and email from Auth and their paginated reports from Listings. The dropdown selects All, Draft, Open, Found, Closed or Recovered and resets pagination. Selecting a draft card opens its saved fields, traits and uploaded photo. The editor reads the existing analysis status and requests only missing operations. Open reports have an **Edit report** link. The editor loads the published details and saves them at their current revision. The trash button opens a confirmation dialog. Confirming deletes a draft and its photo permanently, or withdraws an open report from public view and keeps it in Profile under Closed. The previous `/listings/mine` page redirects here. **Sign out** revokes the browser session in Auth, expires its cookies and returns to the public board. Found filters by report type across states. Recovered selects closed reports with a confirmed recovery.

Report cards load small photo previews as they approach the viewport. Opening a card displays the entire uploaded photo on the report page. Reports without an image remain readable. The byline links to `/profile/:id`, which shows the public username and paginated open reports. Profile cards show the entire thumbnail and retain a compact width on desktop. A green check badge appears beside verified authors and on their profiles. On the private profile, **Verify email** requests a confirmation link for the signed-in account. Returning to the profile tab refreshes its status. A failed author lookup leaves the report readable.

Opening an owned Open Lost report automatically loads the first group of suggestions. If the photo is still processing, the visible page retries the initial search for a short time. Select a suggestion to open its photo, title and match score in a preview. **View full report** opens the Found report even if the photo is unavailable. **Load more** appears below the results when the API returns a continuation and appends the next group in rank order. If the cursor expires, **Reload suggestions** starts a fresh ranking. The panel checks the suggestion version on opening, every 15 seconds while the tab is visible and when you return to the tab. A new match shows **Sugestii noi disponibile** and keeps the displayed cards in order until the owner selects **Show new suggestions**. The browser remembers the acknowledged version for the signed-in owner and report. If browser storage is disabled, the panel remembers it while open.

To request a match, open a suggestion from your Lost report and choose **Request match** in its preview.
The finder opens their own Found report and selects **View options** in **Match requests**.
The preview shows the other report’s photo and the **Approve match** and **Reject match** actions. Approving opens the finder’s **Handover chat**. The Lost owner’s visible report checks pending requests every five seconds and shows **Open chat** when the finder approves. Both owners can reopen the popup from **Match requests**.
The chat stays in the bottom-right corner as you use the rest of the app. Minimize it to keep your draft and see a count of new replies, or select the minimized chat to restore it. Short messages use compact bubbles. Longer messages wrap and preserve paragraph breaks. **Enter** sends a message and **Shift+Enter** adds a line. **Load earlier messages** reveals older messages.

The chat checks for new messages every three seconds while its browser tab is visible, including when minimized. After the handover, the Lost owner selects **Confirm recovery** in the approved match preview. Recovery, cancellation and another invalidation close the chat. Signing out clears the panel. Match requests and chat use the signed-in browser session and its normal refresh flow.

## Session refresh and frontend checks

Auth sets the access and refresh tokens in `HttpOnly` cookies. Angular keeps only the account and expiration metadata in memory and restores it with `POST /api/auth/refresh` at startup, including after F5. Protected requests include the browser session marker and the expected account ID. The API verifies that ID against the signed access token. When access expires, waiting requests share one refresh and can retry a protected request once. Auth rejection clears the session. A temporary outage leaves it available for retry. Browser tabs use an origin-wide Web Lock for login, registration, refresh and logout when supported. [Browser auth contract](../docs/AUTHSERVICE.md#browser-sessions)

From `frontend/`, run `npm ci`, then `npm run lint` and `npm test` with Node 24. ESLint checks TypeScript, inline Angular templates and HTML templates. Angular runs the session tests with Vitest and an HTTP testing backend. From the repository root, `docker build --target checks frontend` runs both checks in the same environment as GitHub Actions.

## Campus map

The editor and board share a Leaflet map. Set the initial centre and zoom in [campus-map.json](public/campus-map.json), or mount that file at `/usr/share/nginx/html/campus-map.json` in the web container for a specific installation. The checked-in coordinates are a Bucharest example. When an editable map opens without a pin, the browser requests permission to centre the view on the device. A denied or unavailable location leaves the campus view usable. A saved pin takes priority. Browsers support device location on HTTPS and localhost. Centring never selects a point. Click, drag the pin, or pan with the keyboard and choose **Pin map centre**. Tiles are requested by the browser from OpenStreetMap with visible attribution. [Tile usage policy](https://operations.osmfoundation.org/policies/tiles/).

## Editing while a photo is analyzed

Draft creation requires a JPEG or PNG. The editor starts Qwen and DINO in the background and checks their status every three seconds. Owners can edit fields, enter traits and save the draft immediately. A spinner next to the traits indicates pending work. Qwen suggestions appear as soon as available and preserve manual choices.

Publication waits for both results unless an analysis request, status check or model fails. The editor also permits manual publication after a timeout (15 seconds per request or five minutes of polling). Required publication fields still apply. Leaving the editor stops its polling; accepted background work is independent of the browser.

## Run in the local cluster

From the repository root, use `./k8s.sh up` for a configured new cluster. With Auth and Listings already running, update only the web application:

```sh
./k8s.sh deploy web
./k8s.sh ui web
```

Open [SmartLost](http://localhost:4200). Keep the forwarding command running while using the site. The [Deployment and Service](../deploy/kubernetes/base/web/) run one Nginx replica in the smartlost namespace.

## Azure staging

The [Azure workload runbook](../deploy/azure/README.md) deploys this same-origin
frontend with public HTTPS. The workload config adapts the Nginx API upstreams
to the internal Container Apps domains. The staging website URL is a Terraform output.

## Develop with live reload

With Auth and Listings reachable locally on ports 5080 and 5082, use Node 24.15+ in the 24.x series and npm. Stop the web port-forward first, or choose another dev port with `npm start -- --port 4201`.

```sh
cd frontend
npm ci
npm start
```

`npm run build` creates the production bundle in `dist/smartlost-web/browser/`. The [Dockerfile](Dockerfile) builds it from the lockfile, updates the Alpine packages in the pinned Nginx base and copies in the compiled assets. Use `frontend/` as its Docker build context. CI scans the resulting image with Trivy for HIGH and CRITICAL findings.

## Source layout

| Directory | Responsibility |
| --- | --- |
| `src/app/core/auth/` | Session, protected report route and JWT interceptor |
| `src/app/features/auth/` | Login, registration and Auth HTTP client |
| `src/app/features/listings/` | Board, detail and report pages, Listings client and DTOs |
| `src/app/shared/` | Error feedback shared across features |
| `public/` | Static assets |

The [Nginx configuration](nginx.conf) and [development proxy](proxy.conf.json) route relative API requests. See the [communication diagram](COMMUNICATION.md) for upstreams and error handling.
