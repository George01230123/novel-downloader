using System;
using System.Collections.Generic;

namespace TomatoBiquga
{
    /// <summary>
    /// 站点能力标志。
    ///
    /// 为什么用能力而不是类型：界面里到处是 `site as BiqugaSite` 这种判断
    /// （SetRefresh / ApplySettings / DownloadWorkersFor 各有一份），
    /// 站点一多就是每加一个站改四处。改成"这个站支持什么"之后，
    /// 界面按能力分支，新增站点不用动界面代码。
    /// </summary>
    [Flags]
    public enum SiteCapabilities
    {
        None = 0,
        /// <summary>支持关键词搜索</summary>
        Search = 1,
        /// <summary>支持直接粘地址 / book_id</summary>
        AddressIntake = 2,
        /// <summary>目录页即详情页（一次请求拿全目录）—— 不需要逐页遍历</summary>
        TocInDetailPage = 4,
        /// <summary>正文是 base64，需要解码</summary>
        Base64Content = 8,
        /// <summary>站点拒绝 .NET(Schannel) 的 TLS 握手，必须走 curl 后端</summary>
        NeedsCurl = 16,
        /// <summary>正文风控敏感，并发只会更快撞验证码（番茄就是这样）</summary>
        SerialOnly = 32,
    }
    public interface IRuleSite
    {
        string Key { get; }
    }
}
