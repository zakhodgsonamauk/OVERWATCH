namespace Overwatch.Audio
{
    internal interface IPocketTtsHost : System.IDisposable
    {
        // Starts the helper on a background thread. Returns at once, never blocks, and is safe to call twice.
        void StartInBackground();

        // http://127.0.0.1:<port>/ once /health says ready; null before that, or when down for the session.
        System.Uri BaseUri { get; }

        // The voices list from /health once ready; null before that.
        System.Collections.Generic.IReadOnlyList<string> Voices { get; }

        // The client reports the helper not answering (connection refused or reset).
        // The host restarts it ONCE per session; after a second crash it stays down.
        void ReportUnreachable();

        // Plain-text log lines; the caller forwards them to the BepInEx log.
        event System.Action<string> Log;
    }
}
