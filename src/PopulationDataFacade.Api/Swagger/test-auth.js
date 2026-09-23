/* Short-lived DHG Test credentials stay in this page's memory. */
(() => {
    "use strict";
    const encoder = new TextEncoder();
    let session = null;
    let expiryTimer;
    let statusElement;
    const status = message => { if (statusElement) statusElement.textContent = message; };
    const base64url = bytes => btoa(String.fromCharCode(...new Uint8Array(bytes)))
        .replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, "");
    const encodeJson = value => base64url(encoder.encode(JSON.stringify(value)));
    const hash = async value => base64url(await crypto.subtle.digest("SHA-256", encoder.encode(value)));
    const decodeJson = value => JSON.parse(new TextDecoder().decode(Uint8Array.from(
        atob(value.replaceAll("-", "+").replaceAll("_", "/")), c => c.charCodeAt(0))));

    function disconnect() {
        session = null;
        clearTimeout(expiryTimer);
        status("Disconnected. Import new test credentials to run a request.");
    }

    async function connect(text) {
        disconnect();
        try {
            const bundle = JSON.parse(text);
            const claims = decodeJson(bundle.accessToken.split(".")[1]);
            const now = Date.now() / 1000;
            if (bundle.origin !== location.origin ||
                claims.iss !== "https://helseid-sts.test.nhn.no" ||
                claims.aud !== "nhn:population-data-facade" ||
                !Number.isFinite(claims.exp) || claims.exp <= now || claims.exp > now + 600 ||
                !(Array.isArray(claims.scope) ? claims.scope : String(claims.scope).split(" "))
                    .includes("nhn:population-data-facade/read")) throw new Error();
            const jwk = bundle.privateJwk;
            if (jwk.kty !== "EC" || jwk.crv !== "P-256" || !jwk.d) throw new Error();
            const publicJwk = { crv: "P-256", kty: "EC", x: jwk.x, y: jwk.y };
            if (await hash(JSON.stringify(publicJwk)) !== claims.cnf?.jkt) throw new Error();
            const key = await crypto.subtle.importKey("jwk", jwk,
                { name: "ECDSA", namedCurve: "P-256" }, false, ["sign"]);
            session = { token: bundle.accessToken, key, publicJwk, expires: claims.exp };
            expiryTimer = setTimeout(disconnect, Math.max(0, claims.exp * 1000 - Date.now()));
            status(`Connected until ${new Date(claims.exp * 1000).toLocaleTimeString()}. Use synthetic DHG Test patients only.`);
        } catch {
            disconnect();
            throw new Error("Credentials are invalid or expired. Run Open-AzureSwagger.ps1 again and paste the new credentials.");
        }
    }

    async function authorize(request) {
        const target = new URL(request.url, location.origin);
        // Never send credentials to a URL supplied by a different specification or server.
        if (target.origin !== location.origin || target.username || target.password)
            throw new Error("Swagger requests must use this API's HTTPS origin.");
        if (target.pathname === "/swagger/v1/swagger.json" || target.pathname === "/openapi/v1.json")
            return request;
        if (!target.pathname.startsWith("/fhir/") && !target.pathname.startsWith("/test/patient-context/"))
            throw new Error("This request is outside the FHIR API.");
        const current = session;
        if (!current || current.expires * 1000 <= Date.now()) {
            disconnect();
            throw new Error("Connect with test credentials at the top of this page before using Try it out.");
        }
        const method = request.method.toUpperCase();
        if (!["GET", "HEAD", "POST"].includes(method)) throw new Error("Unsupported API method.");
        const header = encodeJson({ typ: "dpop+jwt", alg: "ES256", jwk: current.publicJwk });
        const payload = encodeJson({
            jti: crypto.randomUUID(), htm: method, htu: target.origin + target.pathname,
            iat: Math.floor(Date.now() / 1000), ath: await hash(current.token)
        });
        const signingInput = `${header}.${payload}`;
        const signature = await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" },
            current.key, encoder.encode(signingInput));
        // Clone so Swagger's displayed cURL request does not contain credentials.
        return { ...request, credentials: "omit", redirect: "error", headers: {
            ...request.headers, Authorization: `DPoP ${current.token}`,
            DPoP: `${signingInput}.${base64url(signature)}`
        } };
    }

    window.fhirSwagger = { connect, disconnect, authorize };
    document.addEventListener("DOMContentLoaded", () => {
        const panel = document.createElement("section");
        panel.className = "swagger-ui";
        panel.style.cssText = "padding:20px;max-width:1460px;margin:auto;border-bottom:1px solid #ccc";
        panel.setAttribute("aria-label", "DHG Test authentication");
        panel.innerHTML = `<h2>Try the DHG Test API</h2>
            <p>Run <code>./scripts/Open-AzureSwagger.ps1</code> in the repository, then paste the copied credentials below and connect.
            Access lasts five minutes. Start with <strong>GET /fhir/metadata</strong>.</p>
            <form autocomplete="off">
              <label for="test-credentials">Test credentials</label>
              <input id="test-credentials" type="password" autocomplete="off" spellcheck="false" maxlength="20000"
                style="width:min(100%,600px);margin:8px" placeholder="Paste from clipboard" required>
              <button class="btn authorize" type="submit">Connect</button>
              <button class="btn" type="button" id="test-disconnect">Disconnect</button>
            </form><p role="status" aria-live="polite"></p>`;
        document.body.insertBefore(panel, document.getElementById("swagger-ui"));
        statusElement = panel.querySelector('[role="status"]');
        const input = panel.querySelector("input");
        const button = panel.querySelector('[type="submit"]');
        disconnect();
        panel.querySelector("form").addEventListener("submit", async event => {
            event.preventDefault();
            button.disabled = true;
            const credentials = input.value;
            input.value = "";
            try {
                await connect(credentials);
                // Best effort: remove the short-lived credential package from the clipboard.
                try { await navigator.clipboard.writeText(""); } catch { /* browser permission may deny */ }
            } catch (error) { status(error.message); }
            finally { button.disabled = false; }
        });
        panel.querySelector("#test-disconnect").addEventListener("click", () => {
            disconnect();
            location.reload();
        });
    });
    window.addEventListener("pagehide", disconnect);
})();
