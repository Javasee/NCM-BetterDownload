using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace NcmBetterDownload {
    public static class Metadata {
        static string Text(Dictionary<string, object> data, string key) {
            object value; return data.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : "";
        }
        // Windows-legal name for one path segment: no reserved characters, no trailing dots or spaces.
        static string Clean(string text, int limit) {
            var kept = new StringBuilder();
            foreach (char c in text) if (c >= 32 && c != '<' && c != '>' && c != ':' && c != '"' && c != '/' && c != '\\' && c != '|' && c != '?' && c != '*') kept.Append(c);
            string result = kept.ToString().Trim().TrimEnd('.', ' ');
            return result.Length > limit ? result.Substring(0, limit).TrimEnd('.', ' ') : result;
        }
        // The song facts the download ledger needs to key and name a row.
        public sealed class SongInfo {
            public long musicId;
            public string title = "", album = "", albumPic = "";
            public long duration;
            public List<string> artists = new List<string>();
            public List<string> artistIds = new List<string>();
        }
        // Parsed from the NCM "music:" metadata; a missing or unreadable block yields empty fields.
        public static SongInfo Info(byte[] json) {
            var song = new SongInfo();
            if (json == null || json.Length == 0) return song;
            Dictionary<string, object> info = new Dictionary<string, object>();
            try { info = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(json)) ?? info; }
            catch (ArgumentException) { return song; }
            catch (InvalidOperationException) { return song; }
            long id; if (Int64.TryParse(Text(info, "musicId"), out id)) song.musicId = id;
            if (Int64.TryParse(Text(info, "duration"), out id)) song.duration = id;
            song.title = Text(info, "musicName");
            song.album = Text(info, "album");
            song.albumPic = Text(info, "albumPic");
            object artists;
            if (info.TryGetValue("artist", out artists) && artists is IEnumerable)
                foreach (object artist in (IEnumerable)artists) {
                    var pair = artist as IList;
                    if (pair != null && pair.Count > 0 && pair[0] is string) {
                        song.artists.Add((string)pair[0]);
                        song.artistIds.Add(pair.Count > 1 && pair[1] != null ? Convert.ToString(pair[1]) : "0");
                    }
                }
            return song;
        }
        // Library mode destination: <root>\<artist>\<album>\<title> - <artist>.<ext>, from the song's own metadata.
        // The lead artist names the folders; collaborators after a separator do not. Null when the metadata
        // cannot name the file, so the caller keeps the download-relative fallback.
        public static string LibraryPath(string library, byte[] json, string format) {
            if (String.IsNullOrEmpty(library) || json.Length == 0) return null;
            Dictionary<string, object> info = new Dictionary<string, object>();
            try { info = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(json)) ?? info; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            object artists; string first = "";
            if (info.TryGetValue("artist", out artists) && artists is IEnumerable) {
                foreach (object artist in (IEnumerable)artists) {
                    var pair = artist as IList;
                    if (pair != null && pair.Count > 0 && pair[0] is string) { first = (string)pair[0]; break; }
                }
            }
            string title = Clean(Text(info, "musicName"), 100);
            string name = Clean(first.Split(new [] { '/', ';', '、' })[0], 100);
            string album = Clean(Text(info, "album"), 100);
            if (title.Length == 0 || name.Length == 0) return null;
            string dir = Path.Combine(library, name);
            if (album.Length > 0) dir = Path.Combine(dir, album);
            return Path.Combine(dir, title + " - " + name + format);
        }
        public static string Mime(byte[] cover) {
            if (cover.Length >= 8 && cover[0] == 137 && Encoding.ASCII.GetString(cover, 1, 3) == "PNG") return "image/png";
            if (cover.Length >= 3 && cover[0] == 255 && cover[1] == 216) return "image/jpeg";
            return null;
        }
        // Skipped optional details come back as a note; only a failed tag write throws.
        // lyrics goes to FLAC's LYRICS comment, MP3's USLT frame or MP4's ©lyr atom, where most players look for embedded lyrics.
        public static string Embed(string path, string format, byte[] json, byte[] cover, string lyrics, out bool withLyrics) {
            var notes = new List<string>();
            withLyrics = false;
            Dictionary<string, object> info = new Dictionary<string, object>();
            if (json.Length > 0) {
                try { info = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(json)) ?? info; }
                catch (ArgumentException) { notes.Add("歌曲信息无法读取"); }
                catch (InvalidOperationException) { notes.Add("歌曲信息无法读取"); }
            }
            string mime = cover.Length > 0 ? Mime(cover) : null;
            if (cover.Length > 0 && mime == null) notes.Add("封面格式无法识别，未写入封面");
            string type = format == ".flac" ? "taglib/flac" : format == ".m4a" ? "taglib/m4a" : "taglib/mp3";
            using (var audio = TagLib.File.Create(path, type, TagLib.ReadStyle.Average)) {
                string title = Text(info, "musicName"), album = Text(info, "album");
                if (title.Length > 0) audio.Tag.Title = title;
                if (album.Length > 0) audio.Tag.Album = album;
                object artists;
                if (info.TryGetValue("artist", out artists) && artists is IEnumerable) {
                    var names = new List<string>();
                    foreach (object artist in (IEnumerable)artists) {
                        var pair = artist as IList;
                        if (pair != null && pair.Count > 0 && pair[0] is string) names.Add((string)pair[0]);
                    }
                    if (names.Count > 0) audio.Tag.Performers = names.ToArray();
                }
                uint track; if (UInt32.TryParse(Text(info, "track"), out track) && track > 0) audio.Tag.Track = track;
                if (mime != null) {
                    var picture = new TagLib.Picture(new TagLib.ByteVector(cover)) { Type = TagLib.PictureType.FrontCover, MimeType = mime, Description = "Cover" };
                    // Preserve other embedded pictures, replace only the front cover.
                    audio.Tag.Pictures = audio.Tag.Pictures.Where(p => p.Type != TagLib.PictureType.FrontCover).Concat(new TagLib.IPicture[] { picture }).ToArray();
                }
                if (lyrics.Length > 0) audio.Tag.Lyrics = lyrics;
                audio.Save();
            }
            // Verify persistence before committing the final filename.
            using (var check = TagLib.File.Create(path, type, TagLib.ReadStyle.Average)) {
                if (mime != null && !check.Tag.Pictures.Any(p => p.Type == TagLib.PictureType.FrontCover && p.Data.Data.SequenceEqual(cover))) throw new IOException("封面写入验证失败。");
                string title = Text(info, "musicName");
                if (title.Length > 0 && check.Tag.Title != title) throw new IOException("歌曲标签写入验证失败。");
                // Lyrics are a bonus: a missing copy is noted instead of costing the cover and tags.
                if (lyrics.Length > 0) { withLyrics = !String.IsNullOrEmpty(check.Tag.Lyrics); if (!withLyrics) notes.Add("歌词未写入"); }
            }
            return String.Join("；", notes);
        }
    }
}
