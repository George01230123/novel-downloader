using System;
using System.Collections.Generic;
namespace TomatoBiquga { public static class SiteRules {
        public static SiteRule Xbiquwk()
        {
            return new SiteRule
            {
                Key = "xbiquwk",
                DisplayName = "笔尖中文",
                Base = "http://www.xbiquwk.com/",
                Caps = SiteCapabilities.Search | SiteCapabilities.AddressIntake
                     | SiteCapabilities.TocInDetailPage,

                // 搜索表格：<td class="odd"><a href="/1_1245/">剑来</a></td>
                SearchUrl = "http://www.xbiquwk.com/modules/article/search.php",
                SearchIsPost = true,
                SearchForm = new[]
                {
                    new[] { "searchkey", "%s" },
                },
                // ★ 这里**不能**开 SearchResultMustContainKeyword。
                //   实测（2026-10-16，用户报"搜不到万妖圣祖"）：
                //     搜「万妖圣祖」→ 页面里**有 50 条书籍链接**，
                //                     但页面不回显关键词 → 被整批误杀成"无结果"
                //     搜「万相之王」→ 页面恰好回显了关键词 → 能用
                //   于是表现为"同一个站有的词能搜有的不能"，用户完全无法理解。
                //   判断依据不该是"整页有没有这几个字"：那是把"站点回显搜索框内容"
                //   误当成"站点按关键词检索了"。详见 SiteRule 里该字段的注释。
                SearchResultMustContainKeyword = false,
                BookLinkPatterns = new[]
                {
                    "<td class=\"odd\"><a href=\"(/\\d+_\\d+/)\"[^>]*>",
                    "<a href=\"(/\\d+_\\d+/)\"",
                },
                // 搜索表格的列序（实测 2026-10-18）：
                //   0 书名 | 1 最新章节 | 2 作者 | 3 字数 | 4 更新 | 5 状态
                // 以前只取了书名，作者/字数/状态全被丢掉 → 结果列表「作者」列永远是空的。
                SearchAuthorColumn = 2,
                SearchDescColumns = new[] { 3, 5, 4 },   // 字数 · 状态 · 更新

                // 书名/作者/封面/简介全在 og: 元信息里，比抓 #info 的 DOM 稳
                BookTitlePattern = "og:novel:book_name\"\\s+content=\"([^\"]*)\"",
                BookAuthorPattern = "og:novel:author\"\\s+content=\"([^\"]*)\"",
                BookIntroPattern = "og:description\"\\s+content=\"([^\"]*)\"",
                BookCoverPattern = "og:image\"\\s+content=\"([^\"]*)\"",

                // 目录：详情页即目录页。<div id="list"><dl><dd><a href="603316.html">
                // 必须先框住 #list 容器：页面上还有 list/1_1.html（分类页）和
                // paihangbang_allvisit/1.html（排行榜）共 7 个干扰链接。
                TocUrlTemplate = null,
                TocBlockPattern = "<div[^>]*id=\"list\"[^>]*>([\\s\\S]*?)</div>",
                // 捕获组 2 = 章节标题（有了它就不必再去猜标题文字）
                TocLinkPattern = "<dd>\\s*<a href=\"([^\"]+?\\.html)\"[^>]*>([^<]{0,120})</a>",
                TocLinkBase = null,          // 相对详情页：/1_1245/ + 603316.html
                TocLinksAreAbsolute = false,
                TocIsDescending = false,

                // 正文在 <div id="content">；实测该块没有广告行，不需要 strip
                ContentPattern = "<div[^>]*id=\"content\"[^>]*>([\\s\\S]*?)</div>",
                ContentIsBase64 = false,
                ContentStripPattern = null,
                // 章节页是扁平相对地址（/1_1245/603316.html），id 可直接推算 → 可批量
                ChapterPagesAddressableByKey = true,

                KnownTitles = new[] { "剑来" },
            };
        }
}}
