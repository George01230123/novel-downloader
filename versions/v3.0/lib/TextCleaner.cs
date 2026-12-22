using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TomatoBiquga {
    public static class TextCleaner
    {
        /// <summary>强标记：整行几乎不可能是正文（站点固定广告语）</summary>
        private static readonly string[] StrongMarkers = new[]
        {
            "送你一个现金红包", "请关闭浏览器阅读模式", "本站所有内容来源于互联网",
            "最新网址", "请记住本站", "一秒记住",
        };

        /// <summary>弱标记：正文里也可能出现（比如“求推荐票”），只有整行很短才当广告</summary>
        private static readonly string[] WeakMarkers = new[]
        {
            "推荐票", "月票", "加入书签", "手机版", "笔趣阁",
        };

        /// <summary>短行判定阈值：弱标记行超过这个长度就认为是正文</summary>
        private const int WeakMarkerMaxLen = 24;

        /// <summary>
        /// 移动版会把广告**直接拼在正文句子末尾**（不是独立行），例如：
        ///   “……他心中纳闷。还在为找不到的最新章节苦恼？安利一个公众号：rd444?…”
        /// 所以要先按标记把行尾那一段切掉，否则整行过滤会连正文一起丢掉。
        /// </summary>
        private static readonly string[] TrailingAdMarkers = new[]
        {
            "还在为找不到", "安利一个公众号", "不然搜不到哦",
            "关注公众号", "全网免费", "最新章节请", "请记住本书首发",
            // 移动版常见：正文句尾直接拼「有最新章节更新及时」
            // 注意**不能**加裸的「最新章节」—— 「想知道最新章节」是正常表达
            "有最新章节更新",
        };

        /// <summary>
        /// **专指度高的长标记**：这些词组几乎只可能是站点广告，出现即可切，
        /// 不必再判"后面那一段像不像广告"。
        ///
        /// 与 <see cref="TrailingAdMarkers"/> 分两档的原因：标记本身的歧义程度不同。
        ///   · 「一秒记住」「关注公众号」「最新网址」这类**短且会在正常句子里出现**
        ///     （"他能够一秒记住整页内容"），必须再看后文像不像广告；
        ///   · 「帮你找书陪你尬聊」「真人小姐姐在线服务」这种**一整个专属短语**，
        ///     正常小说里不会出现，直接切是安全的。
        /// 一刀切（全部都要第二判据）会漏掉后者的广告；全都不判则误杀前者。
        /// </summary>
        private static readonly string[] UnambiguousAdMarkers = new[]
        {
            "帮你找书", "陪你尬聊", "真人小姐姐在线服务", "小姐姐在线服务",
        };

        /// <summary>
        /// 广告特征词。切下来的那一段里必须有它，才认为"切对了"。
        /// 这是误杀修复的核心：光看"标记出现了"不够，还要看这一段像不像广告。
        /// </summary>
        private static readonly string[] AdWords = new[]
        {
            "公众号", "公众", "公·众", "公.众", "微信", "weixin", "wechat", "vx",
            "书友", "红包", "关注", "加群", "领取", "免费", "最新章节", "网址",
            "看热门", "福利", "点币", "抽奖",
        };

        /// <summary>「公众号」的各种变体写法（移动版故意插 . · 空格 来绕过滤）</summary>
        private static readonly System.Text.RegularExpressions.Regex GzhVariant =
            new System.Text.RegularExpressions.Regex(
                @"(关注|添加|搜索)?\s*(vx|v\.x|VX|微信|weixin|wechat|qq|QQ)?\s*[.·、]?\s*公\s*[.·]?\s*众\s*[.·]?\s*[号號]",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// 整行就是广告的形态（命中即整行丢弃）。
        ///
        /// ★ 每一条都必须**锚定词首**、且用足够长的固定搭配。
        ///
        ///   我第一版把这条写成 `^[★#\s]*【?\s*(领|送|抽|收集|看书福利)`，
        ///   结果从**用户已下载的真实 txt** 里删掉了这些正文：
        ///     「领取丹药宝物的族人们都吃惊的很，一名妇人牵着七岁女儿的手…」
        ///     「领域笼罩释放，让毒潭妖王仿佛陷入泥沼当中。」
        ///     「送君千里，终须一别。圣临山从山头到山脚没有千里…」
        ///     「送来资料的户部官员道：…」
        ///     「送了周泽揩下去后，司仪抹了抹那一脑门的汗。」
        ///   "领/送/抽" 是**小说正文里极常见的动词**（领取、领域、送君、送来、送了…），
        ///   拿它当词首判据等于随机删正文。
        ///
        ///   这是本次改动里最严重的一次自伤 —— 单测语料没覆盖到，
        ///   靠"把清洗器拿真实 txt 跑一遍"才抓出来。README 里那句
        ///   "任何清洗规则改动，先拿真实语料过一遍"就是这个意思。
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex[] AdLinePatterns = new[]
        {
            // ，最快更新神级高手在都市最新章节！
            new System.Text.RegularExpressions.Regex(@"^[，,、]?\s*最快更新.{0,40}?最新章节",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            // 【领红包】… 【送红包】… 【收集免费好书】… 【看书福利】… 【书友福利】…
            // ★ 必须有【】—— 裸的"领取…""送了…"是正常正文。
            // ★ 也不能只认"领/送/抽"打头：【书友福利】【看书领现金】一样常见
            //   （实测从《超神宠兽店》漏出来 6 条，就是因为词首是"书友""看书"）。
            //   改成"方括号内前 12 字里出现广告关键词"。
            new System.Text.RegularExpressions.Regex(
                @"^[★#\s]*【[^】]{0,12}(红包|福利|好书|现金|点币|抽奖|领取|书友)",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            // #送888现金红包#… （# 包裹的话题式广告）
            new System.Text.RegularExpressions.Regex(@"^#\s*(送|领|抽)",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            new System.Text.RegularExpressions.Regex(@"^本书由.{0,12}(整理|制作)",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            new System.Text.RegularExpressions.Regex(@"^（?本章未完",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            new System.Text.RegularExpressions.Regex(@"^交流好书",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            new System.Text.RegularExpressions.Regex(@"^没钱看小说[？?]",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            new System.Text.RegularExpressions.Regex(@"^大家好，我们公众[.·]?号",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            // 站点招牌广告在**标点被剥掉之后**的样子（实测《超神宠兽店》有这种）：
            //   "大家好我们公众号每天都会发现金、点币红包只要关注就可以领取年末最后一次福利请大家抓住机会公众号"
            // 特征：整行没有句末标点 + 极短的行里塞满广告关键词。
            // ★ 判据用"关键词命中 ≥3 处"而不是"包含某个词" ——
            //   作者的话里也常出现"公众号""书友"，但不会在一行里堆三四个。
            new System.Text.RegularExpressions.Regex(
                @"^(?=(?:[^。！？…]*?(公众号|红包|点币|关注|领取|福利)){3})[^。！？…]{0,150}$",
                System.Text.RegularExpressions.RegexOptions.Compiled),
            // 整行就是站点招牌（这些词组本身不会出现在正常小说叙事里）
            new System.Text.RegularExpressions.Regex(@"^(请记住本站|最新网址[:：]|一秒记住|请关闭浏览器阅读模式)"),
        };

        /// <summary>
        /// 反爬水印：实体还原之后才现形的标签（站点把 &lt;span&gt; 写进正文）。
        ///
        /// ★ 要容忍残缺形态，实测见过三种：
        ///   · `&lt;span style='display:none'&gt;…&lt;/span&gt;` —— 正常
        ///   · `&lt;spanstyle='display:none'&gt;…`        —— 标签名和属性之间**没有空格**
        ///   · `&lt;span style='display:none'&gt;…&lt;span` —— 正文末尾被截断，收尾的 `&gt;` 丢了
        /// 所以：标签名后空白可有可无，末尾的 `&gt;` 也允许缺失（截断形态）。
        /// 仍然只认**白名单标签名**，不会碰到「x &lt; y」这种数学比较。
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex RevealedTag =
            new System.Text.RegularExpressions.Regex(
                @"<\s*/?\s*(span|div|p|a|font|b|i|u|em|strong|br|script|style)\s*[^>]{0,400}>" +
                @"|<\s*/?\s*(span|div|p|a|font|b|i|u|em|strong|br|script|style)\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.Multiline
                | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>纯 base64 负载（整行只有 base64 字符且够长）—— 水印的第二种形态</summary>
        private static readonly System.Text.RegularExpressions.Regex Base64Blob =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9+/]{40,}={0,2}$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static bool ContainsAny(string s, string[] words)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var w in words)
                if (s.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>行内有句末标点 → 更像正文（"那本书的笔趣阁版本比这个全。"）</summary>
        private static bool HasSentenceEnd(string t)
        {
            return t.IndexOf('。') >= 0 || t.IndexOf('！') >= 0 || t.IndexOf('？') >= 0
                || t.IndexOf('…') >= 0 || t.IndexOf('”') >= 0
                || t.IndexOf('!') >= 0 || t.IndexOf('?') >= 0;
        }


        /// <summary>
        /// 作者本人写在章节里的话。
        /// 《牧神记》里「关注下我的公众号"宅猪"」是**真的作者留言**，不是站点广告；
        /// 这类行不做整行丢弃，否则就是把作者的话删掉。
        /// </summary>
        private static bool IsAuthorNote(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            if (t.StartsWith("————", StringComparison.Ordinal)) return true;
            if (t.StartsWith("——", StringComparison.Ordinal)) return true;
            if (t.StartsWith("ps：", StringComparison.OrdinalIgnoreCase)) return true;
            if (t.StartsWith("ps:", StringComparison.OrdinalIgnoreCase)) return true;
            if (t.StartsWith("PS：", StringComparison.Ordinal)) return true;
            if (t.StartsWith("作者的话", StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>每丢弃/截断一行就回调一次（默认 null = 不记录）。给"清洗审计"用。</summary>
        public static Action<string, string> OnDrop;

        private static void Note(string why, string line)
        {
            var h = OnDrop;
            if (h != null) { try { h(why, line); } catch { } }
        }

        public static string CleanBody(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (var raw in s.Split('\n'))
            {
                var orig = raw.Trim();
                if (orig.Length == 0) continue;

                var t = StripWatermark(StripPageMark(StripTrailingAd(orig)));
                if (t.Length == 0) { Note("整行切成空", orig); continue; }
                if (IsAdLine(t)) { Note("命中广告行规则", orig); continue; }
                if (t != orig) Note("行尾广告被切", orig);
                sb.Append(t).Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }

        /// <summary>
        /// 切掉行尾拼接的广告。
        ///
        /// ★ 判据分两档，不再"见到标记就切"：
        ///   · <see cref="UnambiguousAdMarkers"/>（专指长短语）→ 出现即切；
        ///   · <see cref="TrailingAdMarkers"/>（短、正常句里也可能有）→ 还要看
        ///     **标记之后那一段像不像广告**（行首则整行是广告）。
        /// 于是：
        ///   「……安利一个公众号：rd444」含"公众号" → 切 ✓
        ///   「他还在为找不到回家的路而发愁。」整段是正常话 → 不切 ✓
        /// 第三道兜底：切完不能让正文只剩两三个字，那多半是切错了。
        /// </summary>
        public static string StripTrailingAd(string line)
        {
            if (string.IsNullOrEmpty(line)) return line;

            // 第一档：专指长短语，出现即切
            foreach (var m in UnambiguousAdMarkers)
                if (CutAt(ref line, m, true)) return line;

            // 第二档：短标记，要第二判据
            foreach (var m in TrailingAdMarkers)
                if (CutAt(ref line, m, false)) return line;

            return line;
        }

        /// <summary>
        /// 在标记处切断。返回 true 表示"这行已经处理完，可以直接返回"。
        /// </summary>
        private static bool CutAt(ref string line, string marker, bool unambiguous)
        {
            int i = line.IndexOf(marker, StringComparison.Ordinal);
            if (i < 0) return false;

            if (!unambiguous && !LooksLikeAppendedAd(line, i)) return false;

            var t = i > 0 ? line.Substring(0, i) : "";
            // 只收掉广告前那些"没写完"的标点；句号/感叹号/问号是句子正常结尾，必须留下
            t = t.TrimEnd(' ', '\u3000', '，', ',', '；', ';', '、', '：', ':');

            if (t.Length == 0) { line = ""; return true; }
            // 切完只剩两三个字 → 多半切错了，宁可留着这行广告
            if (t.Trim().Length < 4) return false;

            line = t;
            return true;
        }

        /// <summary>
        /// 判断"第 i 位这个标记"是不是**站点追加在正文后面的广告**，
        /// 而不是**正文本身正好用到了这个词**。
        ///
        /// 这一条是误杀修复的核心。三条判据，逐步收紧：
        ///
        ///   ① 标记在行首 → 整行就是广告；
        ///   ② 标记之后那一段带**高专指度**的广告特征（链接 / 公众号变体）。
        ///      ★ 刻意**不用宽泛的 AdWords**：它含「免费」「网址」「最新章节」这些正常词，
        ///      拿它判会把「别信什么全网免费的说法。」「他想看看最新章节请往下翻。」
        ///      这种正常句子切掉 —— 两条都是实测踩过的误杀。
        ///   ③ 标记之后**还剩成句的内容**且整行以句末标点收尾 → 是正文用词，别动。
        ///      广告是"贴"在句子末尾的，标记往往就在行尾；
        ///      而「她低声问道：你在关注公众号吗？」标记后面还有"吗？"、整行是正常问句。
        /// </summary>
        private static bool LooksLikeAppendedAd(string line, int i)
        {
            if (i == 0) return true;

            // ★ 核心判据：**标记之前的内容本身像不像一句说完了的话**。
            //
            //   正常句子：「她低声问道：你在关注公众号吗？」
            //             标记前是"她低声问道：你在" —— 既没有句末标点、也没有逗号断句，
            //             读不成一句完整的话 → 标记是句子的一部分，不能切。
            //   拼接广告：「他心中纳闷。还在为找不到的最新章节苦恼？安利一个公众号：rd444」
            //             「他心中纳闷，还在为找不到的最新章节苦恼」
            //             标记前分别是"他心中纳闷。"和"他心中纳闷，" —— 都成句
            //             → 后面全是站点贴上去的，切掉。
            //
            //   这条比"看标点落在哪"稳得多：它问的是
            //   「切完之后剩下的还是不是一句好话」，而那正是我们真正在意的事。
            var head = line.Substring(0, i);
            if (!HasSentenceEnd(head) && head.IndexOf('，') < 0 && head.IndexOf(',') < 0)
                return false;

            var tail = line.Substring(i);
            if (tail.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (tail.IndexOf("www.", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (tail.IndexOf(".com", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (GzhVariant.IsMatch(tail)) return true;
            // 「还在为找不到**最新章节**苦恼」这类专属广告语。
            // ★ 刻意只认这个具体搭配，**不认**裸的"最新章节" ——
            //   「他想看看最新章节请往下翻。」是正常句子，认了就会误杀。
            if (ContainsAny(tail, AdOnlyPhrases)) return true;

            // 没有上述特征时：标记基本就在行尾 → 当广告
            int after = line.Length - i - 1;
            if (after <= 1) return true;

            // 其余含糊情况：**宁可漏删广告**，放过
            return false;
        }

        /// <summary>
        /// **只可能出现在广告里**的搭配（不是单个词，是没法当正常表达用的短语）。
        /// 与宽泛的 <see cref="AdWords"/> 分开，就是为了避免误杀正文。
        /// </summary>
        private static readonly string[] AdOnlyPhrases = new[]
        {
            "最新章节苦恼", "最新章节请", "最新网址", "一秒记住", "请记住本站",
        };

        /// <summary>
        /// 站点自己的页码残留，形如 --1120dmabgioie1777198--&gt;
        /// （移动版偶尔会在正文里插这种标记，必须清掉）
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex PageMark =
            new System.Text.RegularExpressions.Regex(@"--\d{2,6}[a-z]{6,16}\d{4,12}-->",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        public static string StripPageMark(string line)
        {
            if (string.IsNullOrEmpty(line) || line.IndexOf("--", StringComparison.Ordinal) < 0) return line;
            var t = PageMark.Replace(line, "");
            // 整行只有这个标记 → 丢弃
            if (t.Trim().Length == 0) return "";
            return t;
        }

        /// <summary>
        /// 清掉反爬水印。
        ///
        /// 站点把水印写成**转义后的标签**（`&amp;lt;span …&amp;gt;`）+ 一段 base64 塞进正文。
        /// 原来的顺序是「先去标签 → 最后才 HtmlDecode」，于是转义写法在去标签那一步
        /// 还是个 `&amp;lt;span&amp;gt;` 文本、没被删；等实体还原之后它才变成真标签，
        /// 而那时已经没有人再扫一遍了 —— 水印就留在正文里。
        ///
        /// 两道护栏（防止误伤正常正文）：
        ///   · 正则只认**白名单标签名**（span/div/p/a/…），不是 `&lt;\S+&gt;` 通吃，
        ///     所以「他算出了 x &lt; y 的结果。」这种不会碰到这些词；
        ///   · base64 判定要求**整行都是** base64 字符且 ≥ 40 位，
        ///     正常中文句子永远不满足（中文不是 base64 字符集）。
        /// </summary>
        public static string StripWatermark(string line)
        {
            if (string.IsNullOrEmpty(line)) return line;
            var t = line;
            if (t.IndexOf('<') >= 0) t = RevealedTag.Replace(t, "");
            t = t.Trim();
            if (t.Length == 0) return "";
            if (Base64Blob.IsMatch(t)) return "";
            return t;
        }

        /// <summary>这一行是不是"整行都是广告"</summary>
        public static bool IsAdLine(string t)
        {
            if (string.IsNullOrEmpty(t)) return true;

            // 作者的话豁免：那是作者写的，删掉就是毁书
            if (IsAuthorNote(t)) return false;

            // 整行形态匹配（最快最准的一类）
            foreach (var re in AdLinePatterns)
                if (re.IsMatch(t)) return true;

            // 强标记：也要看整行像不像广告 —— 标记在行首、或**行里带明确的广告特征**
            foreach (var m in StrongMarkers)
            {
                int i = t.IndexOf(m, StringComparison.Ordinal);
                if (i < 0) continue;
                if (i == 0) return true;

                // 标记在行中：只有"整行没有任何句末标点 + 含链接或公众号变体"才算广告。
                // ★ 这里刻意**不用宽泛的 AdWords**（它含"网址""最新章节"这些正常词）——
                //   否则「他查到了最新网址，记在了本子上。」「他想看看最新章节请往下翻。」
                //   这种正常句子会被整行删掉。这两条都是实测踩过的误杀。
                if (!HasSentenceEnd(t) &&
                    (t.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     t.IndexOf("www.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     t.IndexOf(".com", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     GzhVariant.IsMatch(t)))
                    return true;
                // 其余情况当正文（「他能够一秒记住整页内容，过目不忘。」就是这种）
            }

            // 「最新网址」这类站点暗号：长行 + 无句末标点 + 含网址特征，才算广告
            if (t.Length > WeakMarkerMaxLen && !HasSentenceEnd(t) &&
                t.IndexOf("最新网址", StringComparison.Ordinal) >= 0)
                return true;

            // 「公众号」变体：整行短、且没有句末标点，才算广告
            if (t.Length <= WeakMarkerMaxLen && !HasSentenceEnd(t) && GzhVariant.IsMatch(t))
                return true;

            // 弱标记：短行 + 没有句末标点 + 标记占比够大，三条同时成立才算广告。
            //
            // ★ 判据是"标记占整行的比例"，不是"标记是否出现"。
            //   「求推荐票」  3/4 = 75% ✓ 广告
            //   「投月票支持作者」2/8 = 25% ✗ 按"宁可漏删"原则放过
            //   「我要给你投月票」2/7 = 29% ✗ 放过 —— 这本来就是正常句子
            //
            // 后两条我**故意**判成正文：它们读起来就是正常小说句子，
            // 而"宁可漏删广告，不可误删正文"是这个类的最高原则。
            // 漏掉一行"投月票支持作者"，用户看得见、手动删一下就好；
            // 删掉一行正文，用户永远不知道自己少了字。
            if (t.Length <= WeakMarkerMaxLen && !HasSentenceEnd(t))
            {
                foreach (var m in WeakMarkers)
                {
                    int i = t.IndexOf(m, StringComparison.Ordinal);
                    if (i < 0) continue;
                    if (m.Length * 3 >= t.Length) return true;
                }
            }
            return false;
        }
    }
}

