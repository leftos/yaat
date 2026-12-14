import { dotnet } from './_framework/dotnet.js';

const is_browser = typeof window != "undefined";
if (!is_browser) throw new Error(`Expected to be running in a browser`);

// Keep the browser's reload shortcuts working even though the Avalonia WASM
// canvas captures keyboard input. Capture phase + programmatic reload bypass
// the canvas's preventDefault, so F5 / Ctrl+R / Cmd+R refresh the page.
window.addEventListener('keydown', (e) => {
    const isReload = e.key === 'F5' || ((e.ctrlKey || e.metaKey) && (e.key === 'r' || e.key === 'R'));
    if (isReload) {
        e.stopImmediatePropagation();
        location.reload();
    }
}, { capture: true });

// Called from C# (MainView) via JSImport to reflect the pending-DCL count
// in the browser tab title, e.g. "(2) OAK - vTDLS (YAAT)".
globalThis.yaatSetTitle = (title) => {
    document.title = title;
};

// Called from C# (MainView) via JSImport on a timer and while the hub connection
// is down: /auth/token re-mints the yaat_session access cookie, which lives an
// hour, so a reconnect after that is not refused. Returns the HTTP status (401:
// the session is refused), or 0 when the request got no answer; C# logs it.
globalThis.yaatRefreshSession = async () => {
    try {
        const response = await fetch('/auth/token', { credentials: 'same-origin', cache: 'no-store' });
        return response.status;
    } catch {
        return 0;
    }
};

const dotnetRuntime = await dotnet
    .withDiagnosticTracing(false)
    .withApplicationArgumentsFromQuery()
    .create();

const config = dotnetRuntime.getConfig();

await dotnetRuntime.runMain(config.mainAssemblyName, [window.location.search, window.location.origin]);
