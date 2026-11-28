using System.Net;

namespace SmartLost.AuthService.Api.Pages;

public static class EmailConfirmationPageRenderer
{
    public static string RenderConfirmationPage(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        string encodedToken = WebUtility.HtmlEncode(token.Trim());

        return RenderPage("Confirm your email", $$"""
        <p id="instructions">Confirm this address to show the verified badge on your SmartLost profile.</p>
        <form id="confirm-form" method="post" action="confirm-email">
            <input type="hidden" id="confirmation-token" name="token" value="{{encodedToken}}" />
            <button type="submit" id="confirm-button">Confirm email</button>
        </form>
        <p id="status" role="status" aria-live="polite"></p>
        """, ConfirmationScript);
    }

    public static string RenderMissingTokenPage()
    {
        return RenderPage("Invalid confirmation link", """
        <p class="error">Open the complete link from your email, or select <strong>Verify email</strong> in your SmartLost profile to request another.</p>
        """);
    }

    private static string RenderPage(string heading, string content, string script = "")
    {
        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1" />
    <meta name="referrer" content="no-referrer" />
    <title>{{heading}} · SmartLost</title>
    <style>
        :root { color-scheme: light; font: 16px/1.5 Inter, system-ui, sans-serif; color: #203b31; background: #f7f8f3; }
        * { box-sizing: border-box; }
        body { margin: 0; }
        header { background: white; border-bottom: 1px solid #d5ddd4; }
        .brand { width: min(1080px, calc(100% - 40px)); min-height: 74px; margin: auto;
            display: flex; align-items: center; gap: 10px; color: #114839;
            font-size: 24px; font-weight: 780; letter-spacing: -.06em; }
        main { width: min(570px, calc(100% - 40px)); margin: 44px auto; padding: clamp(22px, 4vw, 42px);
            background: white; border: 1px solid #d3ded4; border-radius: 14px; }
        h1 { font-size: clamp(30px, 5vw, 46px); letter-spacing: -.045em; line-height: 1.1; margin: 0; }
        p { margin: 16px 0 0; overflow-wrap: anywhere; }
        form { margin-top: 24px; }
        button { width: 100%; padding: 9px 16px; border: 1px solid #114839; border-radius: 8px;
            font: inherit; font-weight: 600; color: white; background: #114839; cursor: pointer; }
        button:hover:enabled { background: #174e40; }
        button:focus-visible { outline: 3px solid #29785d; outline-offset: 3px; }
        button:disabled { opacity: .55; cursor: default; }
        #status:empty { margin: 0; }
        .success, .error { padding: 12px 16px; border-radius: 8px; }
        .success { color: #125842; background: #e3f4ea; }
        .error { color: #8e2b21; background: #fcf0ec; }
        @media (max-width: 560px) {
            .brand, main { width: calc(100% - 24px); }
            main { margin-top: 24px; }
        }
    </style>
</head>
<body>
    <header><div class="brand">
        <svg aria-hidden="true" width="34" height="34" viewBox="0 0 48 48">
            <rect width="48" height="48" rx="12" fill="#114839"/>
            <path d="M9 19h14l5-5 11 10-11 10-5-5H9z" fill="#dcf397"/>
            <circle cx="32" cy="24" r="2" fill="#114839"/>
        </svg>SmartLost
    </div></header>
    <main aria-labelledby="heading">
        <h1 id="heading">{{heading}}</h1>
        {{content}}
    </main>
    {{script}}
</body>
</html>
""";
    }

    private const string ConfirmationScript = """
    <script>
        (function () {
            const form = document.getElementById("confirm-form");
            const tokenInput = document.getElementById("confirmation-token");
            const button = document.getElementById("confirm-button");
            const status = document.getElementById("status");

            form.addEventListener("submit", async function (event) {
                event.preventDefault();
                button.disabled = true;
                status.className = "";
                status.textContent = "Confirming your email address...";

                try {
                    const response = await fetch(window.location.pathname, {
                        method: "POST",
                        headers: {
                            "Content-Type": "application/json",
                            "Accept": "application/json"
                        },
                        body: JSON.stringify({ token: tokenInput.value })
                    });

                    const payload = await response.json().catch(function () { return null; });
                    if (response.ok && payload && payload.emailConfirmed) {
                        form.hidden = true;
                        document.getElementById("instructions").hidden = true;
                        document.getElementById("heading").textContent = "Email verified";
                        status.className = "success";
                        status.textContent = "Your address " + payload.email + " is verified. You can return to your profile.";
                        return;
                    }

                    status.className = "error";
                    status.textContent = (payload && (payload.detail || payload.title)) || "Unable to confirm email.";
                    button.disabled = false;
                } catch (err) {
                    status.className = "error";
                    status.textContent = "Network error while confirming your email. Please try again.";
                    button.disabled = false;
                }
            });
        })();
    </script>
""";
}
