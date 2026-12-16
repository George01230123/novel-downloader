class Probe
{
    public static void Run(string arg)
    {
        Sources.Init();
        try
        {
            if (arg == "core")
            {
                System.Console.WriteLine(Sources.Start().GetSaveDir());
                return;
            }

            bool fan = arg == "fan";
            var title = fan ? "三国演义" : "聊斋志异";
            var list = Sources.Search(title, fan ? 1 : 0);
            System.Console.WriteLine("hits=" + list.Count);
            var b = list.Find(x => x.Title == title && (x.Author ?? "").Contains(fan ? "罗贯中" : "蒲松龄"));
            if (b == null)
                throw new System.Exception("未找到匹配的公版作品，未下载");
            {
                var site = Sources.Get(b);
                b = Sources.Load(b, site);
                System.Console.WriteLine("chapters=" + b.Chapters.Count);
                var j = new Job
                {
                    Book = b,
                    From = fan ? 5 : 2,
                    To = fan ? 6 : 3
                };
                System.Action save = () => Store.Save(new System.Collections.Generic.List<Job> { j });
                Runner.Run(j, a => a(), save);
                save();
                System.Console.WriteLine(j.State + " " + j.Done + " bytes=" + new System.IO.FileInfo(j.FileName).Length);
            }
        }
        catch (System.Exception e)
        {
            System.Console.WriteLine(e.Message);
            System.Environment.ExitCode = 1;
        }
        finally
        {
            Sources.Close();
        }
    }
}
