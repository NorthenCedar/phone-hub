using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

public static class PhoneAlbumIndex
{
    private static readonly Regex Rows = new Regex(
        @"^Row: \d+ _data=(?<path>/[^\r\n]+), bucket_display_name=(?<album>[^\r\n]*), datetaken=(?<taken>\d+|NULL), date_added=(?<added>\d+|NULL), date_modified=(?<modified>\d+|NULL)\r?$",
        RegexOptions.Multiline);

    public sealed class PhotoEntry
    {
        public string Name { get; internal set; }
        public string Path { get; internal set; }
        public long DateMs { get; internal set; }
        public long TakenMs { get; internal set; }
        public string AlbumKey { get; internal set; }
        public bool Directory => false;
        public bool Photo => true;
    }

    public sealed class Album
    {
        public string Key { get; internal set; }
        public string Label { get; internal set; }
        public int Rank { get; internal set; }
        public List<PhotoEntry> Photos { get; internal set; } = new List<PhotoEntry>();
    }

    public static Album[] Parse(byte[] bytes, string sharedRoot, Regex blockedPath)
    {
        string text = Encoding.UTF8.GetString(bytes);
        MatchCollection rows = Rows.Matches(text);
        if (rows.Count == 0 && text.Trim() != "No result found.")
            throw new InvalidOperationException("Android 未返回可用的相册列表。请检查连接后刷新。");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var groups = new Dictionary<string, Album>(StringComparer.Ordinal);
        var photos = new List<PhotoEntry>(rows.Count);
        string prefix = sharedRoot + "/";
        foreach (Match row in rows)
        {
            string path = row.Groups["path"].Value;
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || blockedPath.IsMatch(path) || !seen.Add(path))
                continue;

            int slash = path.LastIndexOf('/');
            string key = path.Substring(0, slash);
            if (!groups.ContainsKey(key))
                groups.Add(key, MakeAlbum(key, row.Groups["album"].Value, sharedRoot));

            long taken = ReadDate(row, "taken", 253402300799999L);
            long date = taken;
            if (date == 0) date = ReadDate(row, "modified", 253402300799L) * 1000L;
            if (date == 0) date = ReadDate(row, "added", 253402300799L) * 1000L;
            photos.Add(new PhotoEntry { Name = path.Substring(slash + 1), Path = path, AlbumKey = key, DateMs = date, TakenMs = taken });
        }

        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var ordered = photos.OrderByDescending(photo => photo.DateMs)
            .ThenBy(photo => photo.Name, comparer).ThenBy(photo => photo.Path, comparer).ToList();
        foreach (PhotoEntry photo in ordered)
            groups[photo.AlbumKey].Photos.Add(photo);

        foreach (var sameName in groups.Values.GroupBy(album => album.Label, comparer))
        {
            if (sameName.Count() <= 1) continue;
            foreach (Album album in sameName)
            {
                string relative = album.Key.Substring(sharedRoot.Length).TrimStart('/');
                if (relative.Length != 0) album.Label += " (" + relative + ")";
            }
        }

        var all = new Album { Key = "", Label = "所有照片", Photos = ordered };
        return new[] { all }.Concat(groups.Values.OrderBy(album => album.Rank)
            .ThenBy(album => album.Label, comparer).ThenBy(album => album.Key, comparer)).ToArray();
    }

    public static Dictionary<string, PhotoEntry> ByPath(Album all) =>
        all.Photos.ToDictionary(photo => photo.Path, StringComparer.Ordinal);

    private static Album MakeAlbum(string key, string label, string root)
    {
        if (label.Length == 0 || label == "NULL")
            label = key == root ? "共享存储" : key.Substring(key.LastIndexOf('/') + 1);

        int rank = 2;
        if (key.Equals(root + "/DCIM/Camera", StringComparison.OrdinalIgnoreCase))
        {
            label = "相机照片";
            rank = 0;
        }
        else if (label.Equals("Screenshots", StringComparison.OrdinalIgnoreCase))
        {
            label = "截屏";
            rank = 1;
        }
        else if (key.Equals(root + "/Download", StringComparison.OrdinalIgnoreCase))
        {
            label = "下载";
        }
        return new Album { Key = key, Label = label, Rank = rank };
    }

    private static long ReadDate(Match row, string field, long maximum)
    {
        long value;
        return long.TryParse(row.Groups[field].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value > 0 && value <= maximum ? value : 0;
    }
}
