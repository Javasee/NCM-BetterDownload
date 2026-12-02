using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace NcmBetterDownload {
    // The client marks a song "downloaded" from its own ledger, Library\webdb.dat: a row in
    // web_offline_track (and its offlineTrack mirror) with a path relative to the download
    // root, checked against the file's existence. Library mode moves the audio elsewhere and
    // recycles the source .ncm, so without a new row the client prunes the old one and the
    // song shows as not downloaded. This writes the row pointing at the filed audio.
    // Every failure here is a note on the job card, never a failed conversion.
    public static class Ledger {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        // The stock client's database; a different install is out of reach without a config field.
        public static string DefaultPath() {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NetEase", "CloudMusic", "Library", "webdb.dat");
        }
        public static string Tool() { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sqlite3.exe"); }
        static string Q(string text) { return "'" + (text ?? "").Replace("'", "''") + "'"; }
        // Runs the script against the database; "" when it lands, otherwise a short reason.
        static string Run(string webdb, string sqlite, string sql) {
            for (int attempt = 0; ; attempt++) {
                var psi = new ProcessStartInfo {
                    FileName = sqlite, Arguments = "\"" + webdb + "\"",
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                try {
                    using (var process = Process.Start(psi)) {
                        process.StandardInput.BaseStream.Write(Utf8.GetBytes(sql), 0, Utf8.GetByteCount(sql));
                        process.StandardInput.Close();
                        string error = process.StandardError.ReadToEnd();
                        process.WaitForExit();
                        if (process.ExitCode == 0 && error.Trim().Length == 0) return "";
                        if (attempt < 2 && error.Contains("locked")) continue;
                        return "下载账本未更新";
                    }
                } catch (Exception) {
                    if (attempt < 2) continue;
                    return "下载账本未更新";
                }
            }
        }
        // One JSON query against the database (sqlite3 -json); "" when there is no answer to use.
        static string Query(string webdb, string sqlite, string sql) {
            try {
                // Windows splits arguments on spaces and only honors double quotes; sqlite3 wants the db first.
                string arg = "\"" + sql.Replace("\"", "\\\"") + "\"";
                var psi = new ProcessStartInfo {
                    FileName = sqlite, Arguments = "-json \"" + webdb + "\" " + arg,
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var process = Process.Start(psi)) {
                    string output = process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    return process.ExitCode == 0 ? output : "";
                }
            } catch (Exception) { return ""; }
        }
        // The song card in the download page's own shape. Facts (album id, cover, duration,
        // privilege flag) come from the client's web_track cache when it has the song, so the
        // card matches what the client shows for its own downloads.
        static Dictionary<string, object> Detail(Metadata.SongInfo song, Dictionary<string, object> cached) {
            string albumId = "0", picId = "", picUrl = song.albumPic;
            long duration = song.duration, flag = 0;
            if (cached != null) {
                long parsed;
                if (Int64.TryParse(Convert.ToString(cached.ContainsKey("duration") ? cached["duration"] : null), out parsed) && parsed > 0) duration = parsed;
                var album = cached.ContainsKey("album") ? cached["album"] as Dictionary<string, object> : null;
                if (album != null) {
                    if (album.ContainsKey("id") && album["id"] != null) albumId = Convert.ToString(album["id"]);
                    if (album.ContainsKey("picId") && album["picId"] != null) picId = Convert.ToString(album["picId"]);
                    if (album.ContainsKey("picUrl") && album["picUrl"] != null) picUrl = Convert.ToString(album["picUrl"]);
                }
                var privilege = cached.ContainsKey("privilege") ? cached["privilege"] as Dictionary<string, object> : null;
                if (privilege != null && privilege.ContainsKey("flag")) Int64.TryParse(Convert.ToString(privilege["flag"]), out flag);
            }
            var artists = new List<object>();
            for (int i = 0; i < song.artists.Count; i++)
                artists.Add(new Dictionary<string, object> {
                    { "name", song.artists[i] }, { "id", i < song.artistIds.Count ? song.artistIds[i] : "0" }
                });
            return new Dictionary<string, object> {
                { "id", song.musicId.ToString() }, { "name", song.title }, { "transNames", new object[0] },
                { "artists", artists },
                { "album", new Dictionary<string, object> { { "id", albumId }, { "name", song.album }, { "picId", picId }, { "picUrl", picUrl } } },
                { "duration", duration }, { "commentThreadId", "" }, { "privilege", new Dictionary<string, object> { { "flag", flag } } }
            };
        }
        // song: parsed from the NCM metadata; musicId 0 (radio programs) records no row.
        // relativePath: the filed audio's path under the download root, e.g. "云村\歌手\专辑\曲名.flac".
        public static string Sync(string webdb, Metadata.SongInfo song, string relativePath, long size, string suffix) {
            if (song == null || song.musicId <= 0 || String.IsNullOrEmpty(relativePath)) return "";
            if (String.IsNullOrEmpty(webdb) || !File.Exists(webdb)) return "下载账本未更新";
            string sqlite = Tool();
            if (!File.Exists(sqlite)) return "下载账本未更新";
            // The client caches each song's card in web_track; a card found there is the one the
            // download page already knows how to render. offlineTrack.jsonStr mirrors the client's
            // own rows field for field, or the download page does not list the song.
            Dictionary<string, object> cached = null;
            try {
                var rows = Json.Deserialize<List<Dictionary<string, object>>>(Query(webdb, sqlite, "SELECT track FROM web_track WHERE tid = " + song.musicId));
                if (rows != null && rows.Count > 0 && rows[0].ContainsKey("track"))
                    cached = Json.Deserialize<Dictionary<string, object>>(Convert.ToString(rows[0]["track"]));
            } catch (ArgumentException) { cached = null; }
            catch (InvalidOperationException) { cached = null; }
            var detail = Detail(song, cached);
            // Lossless formats borrow the client's 999000 bitrate code.
            long bitrate = suffix == "mp3" ? 320000 : 999000;
            long now = NcmBetterDownload.Worker.Now();
            string artist = song.artists.Count > 0 ? song.artists[0] : "";
            string albumId = "album" + ((Dictionary<string, object>)detail["album"])["id"];
            var wrapper = new Dictionary<string, object> {
                { "id", "track-" + song.musicId }, { "type", "track" }, { "typeExtra", new Dictionary<string, object>() },
                { "trackId", song.musicId.ToString() }, { "detail", detail },
                { "bitrate", bitrate }, { "state", 4 }, { "downloadTime", now }, { "completeTime", now },
                { "albumId", albumId }, { "relativePath", relativePath }, { "newRelativePath", relativePath },
                { "realSuffix", suffix }, { "trackName", song.title }, { "artistName", artist }, { "albumName", song.album },
                { "id3State", 1 }, { "fileType", 0 }, { "size", size }, { "md5", "" }, { "volumeDelta", 0 }
            };
            string wrapperJson = Json.Serialize(wrapper);
            string detailJson = Json.Serialize(detail);
            string sql = ".bail on\nPRAGMA busy_timeout=5000;\nBEGIN IMMEDIATE;\n"
                + "INSERT OR REPLACE INTO web_offline_track (id, type, type_extra, track_id, detail, size, dfsid, bitrate, state,"
                + " download_time, complete_time, source_href, source_text, source_extra, album_id, relative_path,"
                + " track_name, artist_name, album_name, id3_state, real_suffix, file_type) VALUES ("
                + Q("offline-" + song.musicId) + ", 1, 0, " + song.musicId + ", " + Q(detailJson) + ", " + size + ", '', " + bitrate + ", 4, "
                + now + ", " + now + ", NULL, NULL, NULL, " + Q(albumId) + ", " + Q(relativePath) + ", "
                + Q(song.title) + ", " + Q(artist) + ", " + Q(song.album) + ", 1, " + Q(suffix) + ", 0);\n"
                + "INSERT OR REPLACE INTO offlineTrack (type, state, completeTime, newRelativePath, trackName,"
                + " artistName, albumName, size, id, jsonStr) VALUES ('track', 4, " + now + ", " + Q(relativePath) + ", "
                + Q(song.title) + ", " + Q(artist) + ", " + Q(song.album) + ", " + size + ", "
                + Q("track-" + song.musicId) + ", " + Q(wrapperJson) + ");\nCOMMIT;\n";
            return Run(webdb, sqlite, sql);
        }
    }
}
