using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using TomatoBiquga;

partial class Tests
{
    static void Bench()
    {
        Runner.Workers = 4;
        var fixture = new Fixture
        {
            Read = id => "第" + id + "章" + new string ('文', 1200)
        };
        for (int round = 0; round < 4; round++)
        {
            var b = new BookInfo
            {
                Title = "基准" + round,
                Site = "xbiquwk",
                Url = "https://www.xbiquwk.com/1_" + (100 + round) + "/"
            };
            for (int i = 1; i <= 300; i++)
                b.Chapters.Add(new ChapterInfo { Id = i.ToString(), Title = "章" + i });
            var j = new Job
            {
                Book = b
            };
            Action run = () => Runner.RunSite(j, a => a(), delegate
            {
            }, fixture);
            var t = Stopwatch.StartNew();
            run();
            var first = t.ElapsedMilliseconds;
            var digest = j.Digest;
            t.Restart();
            run();
            var cached = t.ElapsedMilliseconds;
            if (j.Done != 300 || digest != j.Digest)
                throw new Exception("output mismatch");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
                var f = typeof(Http).GetMethod("FetchWithDotNet", BindingFlags.NonPublic | BindingFlags.Static);
                var work = Task.Run(() =>
                {
                    Http.RequestCanceled = () => j.Stop;
                    try
                    {
                        f.Invoke(null, new object[] { url, null, null, null, null, null });
                    }
                    catch (TargetInvocationException e)
                    {
                        if (!(e.InnerException is WebException || e.InnerException is OperationCanceledException))
                            throw;
                    }
                    finally
                    {
                        Http.RequestCanceled = null;
                    }
                });
                var accept = listener.AcceptTcpClientAsync();
                if (!accept.Wait(5000))
                    throw new Exception("loopback timeout");
                using (var client = accept.Result)
                {
                    var stream = client.GetStream();
                    stream.ReadTimeout = 3000;
                    var reader = new StreamReader(stream);
                    while (!String.IsNullOrEmpty(reader.ReadLine()))
                    {
                    }

                    t.Restart();
                    j.Stop = true;
                    if (!work.Wait(900))
                    {
                        var bytes = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
                        stream.Write(bytes, 0, bytes.Length);
                        if (!work.Wait(4000))
                            throw new Exception("request timeout");
                    }

                    Console.WriteLine("round={0} new_ms={1} cached_ms={2} stop_ms={3} hash={4}", round, first, cached, t.ElapsedMilliseconds, digest);
                }
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
