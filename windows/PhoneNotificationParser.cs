using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

public sealed class PhoneNotification
{
    public string Key { get; }
    public string PackageName { get; }
    public string AppName { get; }
    public string Title { get; }
    public string Body { get; }
    public string VerificationCode { get; }
    public long TimestampMs { get; }
    public long CreationMs { get; }
    public bool IsSms { get; }
    public bool CanCopyContent { get; }

    public PhoneNotification(string key, string packageName, string appName, string title, string body,
        string verificationCode, long timestampMs, bool isSms, bool canCopyContent = false, long creationMs = 0)
    {
        Key = key ?? "";
        PackageName = packageName ?? "";
        AppName = appName ?? "";
        Title = title ?? "";
        Body = body ?? "";
        VerificationCode = string.IsNullOrEmpty(verificationCode) ? null : verificationCode;
        TimestampMs = timestampMs;
        CreationMs = creationMs > 0 ? creationMs : timestampMs;
        IsSms = isSms;
        CanCopyContent = canCopyContent;
    }
}

public static class PhoneNotificationParser
{
    private static readonly Dictionary<string, string> KnownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.android.mms"] = "短信",
        ["com.oplus.mms"] = "短信",
        ["com.coloros.mms"] = "短信",
        ["com.google.android.apps.messaging"] = "短信",
        ["com.tencent.mm"] = "微信",
        ["com.tencent.mobileqq"] = "QQ",
        ["com.tencent.tim"] = "TIM",
        ["com.tencent.qqlite"] = "QQ轻聊版",
        ["com.tencent.wework"] = "企业微信",
        ["org.telegram.messenger"] = "Telegram",
        ["org.telegram.messenger.web"] = "Telegram",
        ["com.alibaba.android.rimet"] = "钉钉",
        ["com.ss.android.lark"] = "飞书",
        ["com.eg.android.AlipayGphone"] = "支付宝",
        ["com.taobao.taobao"] = "淘宝",
        ["com.jingdong.app.mall"] = "京东",
        ["com.xunmeng.pinduoduo"] = "拼多多",
        ["com.xingin.xhs"] = "小红书",
        ["com.ss.android.ugc.aweme"] = "抖音",
        ["tv.danmaku.bili"] = "哔哩哔哩",
        ["com.zhihu.android"] = "知乎",
        ["com.sina.weibo"] = "微博",
        ["com.tencent.androidqqmail"] = "QQ邮箱",
        ["com.netease.mail"] = "网易邮箱",
        ["com.google.android.gm"] = "Gmail",
        ["com.microsoft.office.outlook"] = "Outlook",
        ["com.sankuai.meituan"] = "美团",
        ["me.ele"] = "饿了么",
        ["com.sf.activity"] = "顺丰速运",
        ["com.cainiao.wireless"] = "菜鸟",
        ["com.android.incallui"] = "电话",
        ["com.android.dialer"] = "电话",
        ["com.android.calendar"] = "日历",
        ["com.coloros.calendar"] = "日历",
        ["com.android.shell"] = "测试通知"
    };

    private static readonly HashSet<string> SmsPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.android.mms",
        "com.oplus.mms",
        "com.coloros.mms",
        "com.google.android.apps.messaging"
    };

    private static readonly HashSet<string> ChatCopyPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.tencent.mm",
        "com.tencent.mobileqq",
        "com.tencent.tim",
        "com.tencent.qqlite",
        "com.tencent.wework"
    };

    private static readonly HashSet<string> IgnoredPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "android",
        "io.northcedar.phonehub",
        "com.android.systemui",
        "com.coloros.systemui",
        "com.oplus.systemui",
        "com.oplus.battery",
        "com.oplus.notificationmanager",
        "com.oplus.screenshot",
        "com.coloros.screenshot",
        "com.android.providers.downloads",
        "com.android.settings",
        "com.coloros.safecenter",
        "com.oplus.safecenter",
        "com.android.networkstack"
    };

    private static readonly Regex HeaderPkgRegex = new(@"\bpkg=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex ExtraLineRegex = new(@"^\s{6,}(?<name>[A-Za-z0-9_.\-]+)=(?<type>[A-Za-z0-9_.\[\]$]+)\s+\((?<val>.*)$", RegexOptions.Compiled);
    private static readonly Regex ActionLineRegex = new(@"^\s*\[\d+\]\s+""(?<title>[^""]+)""", RegexOptions.Compiled);
    private static readonly Regex ActionParenRegex = new(@"Action\([^)]*title=(?<title>[^,)\r\n]+)", RegexOptions.Compiled);
    private static readonly Regex LongFieldRegex = new(@"^\s*(?<name>mCreationTimeMs|mUpdateTimeMs|mInterruptionTimeMs|mRankingTimeMs)=(?<val>\d+)", RegexOptions.Compiled);
    private static readonly Regex MessageBundleRegex = new(@"Bundle\[\{[^}]*\}\]", RegexOptions.Compiled);
    private static readonly Regex ActionOtpRegex = new(@"(?:复制|拷贝|copy).{0,10}?(?<code>[A-Za-z0-9]{4,8})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OtpKeywordRegex = new(
        @"(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|认证码|随机码|激活码|短信码|一次性密码|verification\s*code|security\s*code|auth(?:entication)?\s*code|passcode|\botp\b|\bpin\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DirectAfterKeywordRegex = new(
        @"(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|认证码|随机码|激活码|短信码|一次性密码|verification\s*code|security\s*code|passcode|\botp\b|\bpin\b)\s*(?:为|是|:|：|is)?\s*[【\[「『(（""'`]?\s*(?<code>\d{4,8}|(?=[A-Za-z0-9]*\d{2})[A-Za-z0-9]{4,8})\s*[】\]」』)）""'`]?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DirectBeforeKeywordRegex = new(
        @"[【\[「『(（""'`]?(?<code>\d{4,8})[】\]」』)）""'`]?\s*(?:是您的|为您的|为|是)?\s*(?:[^，。！？,\.!?\n]{0,8})?(?:验证码|校验码|动态码|动态密码|确认码|安全码|登录码|认证码|一次性密码|verification\s*code|passcode|\botp\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex GenericDigitCandidateRegex = new(@"(?<![A-Za-z0-9\-:\.])(?<code>\d{4,8})(?![A-Za-z0-9\-:\.])", RegexOptions.Compiled);
    private static readonly Regex PhoneLikeRegex = new(@"^1[3-9]\d{9}$", RegexOptions.Compiled);

    public static List<PhoneNotification> ParseBatch(string rawOutput)
    {
        var results = new List<PhoneNotification>();
        if (string.IsNullOrEmpty(rawOutput))
            return results;

        string[] blocks = rawOutput.Split('\0');
        foreach (string block in blocks)
        {
            if (!block.StartsWith("LLNTF:", StringComparison.Ordinal))
                continue;
            int newline = block.IndexOf('\n');
            if (newline < 0)
                continue;
            string key = block.Substring(6, newline - 6).Trim();
            string payload = block.Substring(newline + 1);
            var item = ParseRecord(key, payload);
            if (item != null)
                results.Add(item);
        }
        return results;
    }

    public static PhoneNotification ParseRecord(string key, string dump)
    {
        if (string.IsNullOrWhiteSpace(dump))
            return null;

        string pkg = null;
        string flags = "";
        string tickerText = null;
        long creationMs = 0, updateMs = 0, interruptionMs = 0, rankingMs = 0;
        var extras = new Dictionary<string, string>(StringComparer.Ordinal);
        var actions = new List<string>();

        string[] lines = dump.Replace("\r\n", "\n").Split('\n');
        bool inExtras = false;
        bool inActions = false;
        string currentExtraKey = null;
        var currentExtraValue = new StringBuilder();

        void FlushExtra()
        {
            if (currentExtraKey == null)
                return;
            string value = currentExtraValue.ToString();
            if (value.EndsWith(")", StringComparison.Ordinal))
                value = value.Substring(0, value.Length - 1);
            extras[currentExtraKey] = value.Trim();
            currentExtraKey = null;
            currentExtraValue.Clear();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (pkg == null && line.Contains("NotificationRecord(", StringComparison.Ordinal))
            {
                var m = HeaderPkgRegex.Match(line);
                if (m.Success) pkg = m.Groups[1].Value;
                continue;
            }

            if (inExtras)
            {
                if (line.StartsWith("    }", StringComparison.Ordinal) || line.Trim() == "}")
                {
                    FlushExtra();
                    inExtras = false;
                    continue;
                }
                var em = ExtraLineRegex.Match(line);
                if (em.Success)
                {
                    FlushExtra();
                    currentExtraKey = em.Groups["name"].Value;
                    currentExtraValue.Append(em.Groups["val"].Value);
                }
                else if (currentExtraKey != null)
                {
                    currentExtraValue.Append('\n').Append(line);
                }
                continue;
            }

            if (inActions)
            {
                if (line.StartsWith("    }", StringComparison.Ordinal) || line.Trim() == "}")
                {
                    inActions = false;
                    continue;
                }
                var am = ActionLineRegex.Match(line);
                if (am.Success) actions.Add(am.Groups["title"].Value.Trim());
                else
                {
                    var ap = ActionParenRegex.Match(line);
                    if (ap.Success) actions.Add(ap.Groups["title"].Value.Trim());
                }
                continue;
            }

            string trimmed = line.Trim();
            if (trimmed == "extras={")
            {
                inExtras = true;
                continue;
            }
            if (trimmed == "actions={" || trimmed.StartsWith("actions=[", StringComparison.Ordinal))
            {
                inActions = true;
                continue;
            }
            if (trimmed.StartsWith("flags=", StringComparison.Ordinal) && flags.Length == 0)
            {
                flags = trimmed.Substring(6);
                continue;
            }
            if (trimmed.StartsWith("tickerText=", StringComparison.Ordinal))
            {
                string t = trimmed.Substring(11).Trim();
                if (t.Length > 0 && t != "null") tickerText = t;
                continue;
            }
            if (trimmed.StartsWith("actions=", StringComparison.Ordinal))
            {
                var ap = ActionParenRegex.Match(trimmed);
                if (ap.Success) actions.Add(ap.Groups["title"].Value.Trim());
                continue;
            }

            var lm = LongFieldRegex.Match(line);
            if (lm.Success && long.TryParse(lm.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts))
            {
                switch (lm.Groups["name"].Value)
                {
                    case "mCreationTimeMs": creationMs = ts; break;
                    case "mUpdateTimeMs": updateMs = ts; break;
                    case "mInterruptionTimeMs": interruptionMs = ts; break;
                    case "mRankingTimeMs": rankingMs = ts; break;
                }
            }
        }
        FlushExtra();

        if (string.IsNullOrEmpty(pkg) || IgnoredPackages.Contains(pkg))
            return null;
        if (HasFlag(flags, "ONGOING_EVENT") || HasFlag(flags, "FOREGROUND_SERVICE") || HasFlag(flags, "GROUP_SUMMARY"))
            return null;
        if (extras.TryGetValue("android.progressIndeterminate", out string indet) && indet == "true")
            return null;

        bool isSms = SmsPackages.Contains(pkg);
        string title = PickFirst(extras, "android.conversationTitle", "android.title");
        string body = PickBestBody(extras, tickerText, out string messageSender);
        if (!string.IsNullOrEmpty(messageSender) && !string.IsNullOrEmpty(title) &&
            !title.Contains(messageSender, StringComparison.Ordinal) &&
            !body.StartsWith(messageSender + ":", StringComparison.Ordinal) &&
            !body.StartsWith(messageSender + "：", StringComparison.Ordinal))
        {
            body = messageSender + "：" + body;
        }
        else if (string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(messageSender))
        {
            title = messageSender;
        }

        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
            return null;

        string appName = ResolveAppName(pkg);
        if (string.IsNullOrWhiteSpace(title))
            title = appName;

        string code = ExtractVerificationCode(title, body, actions, isSms);
        // Ignore mInterruptionTimeMs and mRankingTimeMs: Android/ColorOS updates them when pulling down the notification shade.
        long stableCreation = creationMs > 0 ? creationMs : updateMs;
        long timestamp = Math.Max(creationMs, updateMs);
        return new PhoneNotification(key, pkg, appName, title.Trim(), (body ?? "").Trim(), code, timestamp, isSms,
            ChatCopyPackages.Contains(pkg), stableCreation);
    }

    private static bool HasFlag(string flags, string token) =>
        !string.IsNullOrEmpty(flags) && flags.Contains(token, StringComparison.Ordinal);

    private static string PickFirst(Dictionary<string, string> extras, params string[] keys)
    {
        foreach (string k in keys)
        {
            if (extras.TryGetValue(k, out string v) && !string.IsNullOrWhiteSpace(v) && v != "null")
                return v.Trim();
        }
        return "";
    }

    private static string PickBestBody(Dictionary<string, string> extras, string tickerText, out string latestSender)
    {
        latestSender = null;
        string bigText = PickFirst(extras, "android.bigText");
        string text = PickFirst(extras, "android.text");

        if (extras.TryGetValue("android.messages", out string messagesRaw) && !string.IsNullOrWhiteSpace(messagesRaw))
        {
            var matches = MessageBundleRegex.Matches(messagesRaw);
            if (matches.Count > 0)
            {
                string lastBundle = matches[matches.Count - 1].Value;
                string msgText = ExtractBundleField(lastBundle, "text");
                string sender = ExtractBundleField(lastBundle, "sender");
                if (!string.IsNullOrWhiteSpace(msgText))
                {
                    latestSender = sender;
                    if (msgText.Length >= bigText.Length && msgText.Length >= text.Length)
                        return msgText;
                }
            }
        }

        if (!string.IsNullOrEmpty(bigText) && bigText.Length >= text.Length)
            return bigText;
        if (!string.IsNullOrEmpty(text))
            return text;

        if (extras.TryGetValue("android.textLines", out string linesRaw) && !string.IsNullOrWhiteSpace(linesRaw))
        {
            string trimmed = linesRaw.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
                trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();
            if (!string.IsNullOrEmpty(trimmed))
                return trimmed;
        }

        string subText = PickFirst(extras, "android.subText");
        if (!string.IsNullOrEmpty(subText))
            return subText;
        return tickerText ?? "";
    }

    private static string ExtractBundleField(string bundle, string field)
    {
        int start = bundle.IndexOf(field + "=", StringComparison.Ordinal);
        if (start < 0)
            return null;
        start += field.Length + 1;
        int end = bundle.Length;
        foreach (string marker in new[] { ", time=", ", sender=", ", sender_person=", ", text=", ", type=", ", uri=", "}]" })
        {
            int idx = bundle.IndexOf(marker, start, StringComparison.Ordinal);
            if (idx >= 0 && idx < end) end = idx;
        }
        string val = bundle.Substring(start, end - start).Trim();
        return val == "null" ? null : val;
    }

    public static string ResolveAppName(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return "手机通知";
        if (KnownApps.TryGetValue(packageName, out string name))
            return name;
        int dot = packageName.LastIndexOf('.');
        string tail = dot >= 0 && dot < packageName.Length - 1 ? packageName.Substring(dot + 1) : packageName;
        return char.ToUpperInvariant(tail[0]) + tail.Substring(1);
    }

    public static string ExtractVerificationCode(string title, string body, IReadOnlyList<string> actions, bool isSms)
    {
        if (actions != null)
        {
            foreach (string action in actions)
            {
                if (string.IsNullOrWhiteSpace(action))
                    continue;
                var m = ActionOtpRegex.Match(action);
                if (m.Success)
                {
                    string candidate = m.Groups["code"].Value;
                    if (IsValidCodeCandidate(candidate, action, m.Groups["code"].Index))
                        return candidate;
                }
            }
        }

        string combined = string.IsNullOrEmpty(body) ? (title ?? "") : (string.IsNullOrEmpty(title) ? body : title + "\n" + body);
        if (string.IsNullOrWhiteSpace(combined))
            return null;

        var keywordMatch = OtpKeywordRegex.Match(combined);
        if (!keywordMatch.Success)
            return null;

        var after = DirectAfterKeywordRegex.Match(combined);
        if (after.Success)
        {
            string candidate = after.Groups["code"].Value;
            if (IsValidCodeCandidate(candidate, combined, after.Groups["code"].Index))
                return candidate;
        }

        var before = DirectBeforeKeywordRegex.Match(combined);
        if (before.Success)
        {
            string candidate = before.Groups["code"].Value;
            if (IsValidCodeCandidate(candidate, combined, before.Groups["code"].Index))
                return candidate;
        }

        if (!isSms && !combined.Contains("验证码", StringComparison.Ordinal) &&
            !combined.Contains("校验码", StringComparison.Ordinal) &&
            !combined.Contains("动态码", StringComparison.Ordinal))
        {
            return null;
        }

        string best = null;
        int bestDistance = int.MaxValue;
        foreach (Match m in GenericDigitCandidateRegex.Matches(combined))
        {
            string candidate = m.Groups["code"].Value;
            int idx = m.Groups["code"].Index;
            if (!IsValidCodeCandidate(candidate, combined, idx))
                continue;
            int dist = Math.Abs(idx - keywordMatch.Index);
            if (dist < bestDistance)
            {
                bestDistance = dist;
                best = candidate;
            }
        }
        return bestDistance <= 36 ? best : null;
    }

    private static bool IsValidCodeCandidate(string candidate, string context, int index)
    {
        if (string.IsNullOrEmpty(candidate) || candidate.Length < 4 || candidate.Length > 8)
            return false;
        if (PhoneLikeRegex.IsMatch(candidate))
            return false;

        int end = index + candidate.Length;
        if (end < context.Length)
        {
            char next = context[end];
            if (next == '年' || next == '月' || next == '日' || next == '元' || next == '块' || next == '%' || next == '分')
                return false;
        }
        if (index > 0)
        {
            char prev = context[index - 1];
            if (prev == '¥' || prev == '￥' || prev == '$')
                return false;
        }
        if (candidate.Length == 4 && (candidate.StartsWith("202", StringComparison.Ordinal) || candidate.StartsWith("201", StringComparison.Ordinal)))
        {
            if (end < context.Length && (context[end] == '-' || context[end] == '/' || context[end] == '年'))
                return false;
        }
        return true;
    }
}

public sealed class PhoneNotificationTracker
{
    private const int MaxFingerprintHistory = 512;
    private readonly Dictionary<string, (long CreationMs, string Title, string Body, int MissingPolls)> seen = new(StringComparer.Ordinal);
    private readonly HashSet<string> notifiedFingerprints = new(StringComparer.Ordinal);
    private readonly Queue<string> fingerprintOrder = new();
    private readonly Dictionary<string, DateTime> recentContent = new(StringComparer.Ordinal);
    private bool initialized;

    public void Reset()
    {
        seen.Clear();
        recentContent.Clear();
        initialized = false;
    }

    private void RememberFingerprint(string fp)
    {
        if (string.IsNullOrEmpty(fp) || !notifiedFingerprints.Add(fp))
            return;
        fingerprintOrder.Enqueue(fp);
        while (fingerprintOrder.Count > MaxFingerprintHistory)
            notifiedFingerprints.Remove(fingerprintOrder.Dequeue());
    }

    private static string KeyFingerprint(PhoneNotification item) =>
        "K\u001F" + item.Key + "\u001F" + item.CreationMs + "\u001F" + item.Title + "\u001F" + item.Body;

    private static string ContentFingerprint(PhoneNotification item) =>
        item.CreationMs > 0
            ? "C\u001F" + item.PackageName + "\u001F" + item.CreationMs + "\u001F" + item.Title + "\u001F" + item.Body
            : null;

    private void RecordSeen(PhoneNotification item)
    {
        seen[item.Key] = (item.CreationMs, item.Title, item.Body, 0);
        RememberFingerprint(KeyFingerprint(item));
        RememberFingerprint(ContentFingerprint(item));
    }

    public List<PhoneNotification> Update(IEnumerable<PhoneNotification> current)
    {
        var fresh = new List<PhoneNotification>();
        var activeKeys = new HashSet<string>(StringComparer.Ordinal);
        DateTime now = DateTime.UtcNow;

        if (!initialized)
        {
            if (current != null)
            {
                foreach (var item in current)
                {
                    if (item == null || string.IsNullOrEmpty(item.Key)) continue;
                    RecordSeen(item);
                }
            }
            initialized = true;
            return fresh;
        }

        if (current != null)
        {
            foreach (var item in current)
            {
                if (item == null || string.IsNullOrEmpty(item.Key)) continue;
                activeKeys.Add(item.Key);

                bool hasPrev = seen.TryGetValue(item.Key, out var prev);
                bool contentChanged = !hasPrev || prev.Title != item.Title || prev.Body != item.Body;
                bool recreated = hasPrev && item.CreationMs > 0 && prev.CreationMs > 0 && item.CreationMs > prev.CreationMs;

                string keyFp = KeyFingerprint(item);
                string contentFp = ContentFingerprint(item);
                bool alreadyNotified = notifiedFingerprints.Contains(keyFp) ||
                    (contentFp != null && notifiedFingerprints.Contains(contentFp));

                RecordSeen(item);

                if ((!contentChanged && !recreated) || alreadyNotified)
                    continue;

                string contentKey = item.PackageName + "\u001F" + item.Title + "\u001F" + item.Body;
                if (recentContent.TryGetValue(contentKey, out DateTime lastAt) && (now - lastAt).TotalSeconds < 5.0)
                    continue;
                recentContent[contentKey] = now;
                fresh.Add(item);
            }
        }

        // Grace period before pruning missing keys so a single transient poll hiccup or shade toggle never wipes state.
        var toUpdate = new List<(string Key, long CreationMs, string Title, string Body, int Missing)>();
        var toRemove = new List<string>();
        foreach (var kv in seen)
        {
            if (activeKeys.Contains(kv.Key)) continue;
            int missing = kv.Value.MissingPolls + 1;
            if (missing >= 5) toRemove.Add(kv.Key);
            else toUpdate.Add((kv.Key, kv.Value.CreationMs, kv.Value.Title, kv.Value.Body, missing));
        }
        foreach (var entry in toUpdate)
            seen[entry.Key] = (entry.CreationMs, entry.Title, entry.Body, entry.Missing);
        foreach (string key in toRemove)
            seen.Remove(key);

        if (recentContent.Count > 64)
        {
            var expired = new List<string>();
            foreach (var entry in recentContent)
                if ((now - entry.Value).TotalSeconds >= 10.0) expired.Add(entry.Key);
            foreach (string k in expired) recentContent.Remove(k);
        }

        return fresh;
    }
}
