using System;
using System.IO;
using System.Net;
using System.Text;

/// <summary>
/// Разведчик HTTP: GET/POST с куками и доверием любому сертификату.
/// Тот же стек (HttpWebRequest, .NET Framework), что и в лаунчере.
///
/// probe.exe <url> [file:&lt;path&gt; | &lt;urlencoded body&gt;] [--header Name:Value] [--max N]
/// </summary>
internal static class Probe
{
    private static readonly CookieContainer Jar = new CookieContainer();

    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.WriteLine("usage: probe.exe <url> [file:<path>|body] [--max N]");
            return 2;
        }

        ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768;

        string url = args[0];
        string data = null;
        int max = 6000;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--max" && i + 1 < args.Length) { max = int.Parse(args[++i]); continue; }
            if (args[i].StartsWith("file:")) { data = File.ReadAllText(args[i].Substring(5)); continue; }
            data = args[i];
        }

        return Send(url, data, max);
    }

    private static int Send(string url, string data, int max)
    {
        try
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.CookieContainer = Jar;
            req.AllowAutoRedirect = false;
            req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;

            if (data != null)
            {
                req.Method = "POST";
                req.ContentType = data.TrimStart().StartsWith("{")
                    ? "application/json"
                    : "application/x-www-form-urlencoded";
                byte[] payload = Encoding.UTF8.GetBytes(data);
                req.ContentLength = payload.Length;
                using (var s = req.GetRequestStream()) s.Write(payload, 0, payload.Length);
            }

            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                Print(resp, max);
            }
            return 0;
        }
        catch (WebException we)
        {
            Console.WriteLine("WEBEX: " + we.Status + " " + we.Message);
            var resp = we.Response as HttpWebResponse;
            if (resp != null) Print(resp, max);
            return 1;
        }
        catch (Exception e)
        {
            Console.WriteLine("EX: " + e.Message);
            return 1;
        }
    }

    private static void Print(HttpWebResponse resp, int max)
    {
        Console.WriteLine("HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription);
        foreach (string h in resp.Headers.AllKeys)
            Console.WriteLine("  " + h + ": " + resp.Headers[h]);

        Console.WriteLine("--- cookies ---");
        foreach (Cookie c in Jar.GetCookies(resp.ResponseUri))
            Console.WriteLine("  " + c.Name + " = " + c.Value);

        Console.WriteLine("--- body ---");
        using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
        {
            string body = reader.ReadToEnd();
            if (body.Length > max) body = body.Substring(0, max) + "\n...[truncated]";
            Console.WriteLine(body);
        }
    }
}
