using System;
using System.Net.Http;
using System.Threading;

namespace MouseTray.Gui;

/// <summary>
/// "mousetray-gui --check-update": asks GitHub for the newest release, writes the outcome where both programs
/// read it, prints "version|address" when there is a newer one, and leaves. No window is opened.
/// The request carries nothing but the program's name and version.
/// </summary>
internal static class UpdateFetch
{
    /// <param name="current">The version to compare with; the running one unless a test gives another.</param>
    public static int Run(string? current)
    {
        current ??= Updates.Current;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            using var request = new HttpRequestMessage(HttpMethod.Get, Updates.LatestApi);
            request.Headers.UserAgent.ParseAdd("MouseTray/" + Updates.Current);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var response = http.Send(request, cancel.Token);
            if ((int)response.StatusCode == 404)
            {
                Updates.Save(null); // no release yet
                return 0;
            }
            if (!response.IsSuccessStatusCode) return 1; // keep what was known
            using var reader = new System.IO.StreamReader(response.Content.ReadAsStream(cancel.Token));
            var info = Updates.FromJson(reader.ReadToEnd(), current);
            Updates.Save(info);
            if (info != null) Console.WriteLine(info.Version + "|" + info.Url);
            return 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("update check failed: " + ex.Message);
            return 1;
        }
    }
}
