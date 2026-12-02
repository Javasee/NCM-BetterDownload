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
        // song: parsed from the NCM metadata; musicId 0 (radio programs) records no row.
        // relativePath: the filed audio's path under the download root, e.g. "云村\歌手\专辑\曲名.flac".
        public static string Sync(string webdb, Metadata.SongInfo song, string relativePath, long size, string suffix) {
            if (song == null || song.musicId <= 0 || String.IsNullOrEmpty(relativePath)) return "";
            if (String.IsNullOrEmpty(webdb) || !File.Exists(webdb)) return "下载账本未更新";
            string sqlite = Tool();
            if (!File.Exists(sqlite)) return "下载账本未更新";
            // The rows mirror what the client writes for its own downloads. detail/jsonStr carry
            // the song card in the client's old API shape; lossless formats borrow the client's
            // 999000 bitrate code.
            var artists = new List<object>();
            foreach (string name in song.artists) artists.Add(new Dictionary<string, object> { { "name", name }, { "id", 0 } });
            string detail = Json.Serialize(new Dictionary<string, object> {
                { "id", song.musicId }, { "name", song.title }, { "alias", new object[0] }, { "transNames", new object[0] },
                { "artists", artists }, { "album", new Dictionary<string, object> { { "name", song.album }, { "id", 0 } } },
                { "duration", 0 }, { "copyrightId", 0 }
            });
            string wrapper = Json.Serialize(new Dictionary<string, object> {
                { "id", "track-" + song.musicId }, { "type", "track" }, { "typeExtra", new Dictionary<string, object>() },
                { "trackId", song.musicId.ToString() }, { "detail", Json.Deserialize<Dictionary<string, object>>(detail) }
            });
            string artist = song.artists.Count > 0 ? song.artists[0] : "";
            long now = NcmBetterDownload.Worker.Now();
            long bitrate = suffix == "mp3" ? 320000 : 999000;
            string sql = ".bail on\nPRAGMA busy_timeout=5000;\nBEGIN IMMEDIATE;\n"
                + "INSERT OR REPLACE INTO web_offline_track (id, type, type_extra, track_id, detail, size, dfsid, bitrate, state,"
                + " download_time, complete_time, source_href, source_text, source_extra, album_id, relative_path,"
                + " track_name, artist_name, album_name, id3_state, real_suffix, file_type) VALUES ("
                + Q("offline-" + song.musicId) + ", 1, 0, " + song.musicId + ", " + Q(detail) + ", " + size + ", '', " + bitrate + ", 4, "
                + now + ", " + now + ", NULL, NULL, NULL, '0', " + Q(relativePath) + ", "
                + Q(song.title) + ", " + Q(artist) + ", " + Q(song.album) + ", 1, " + Q(suffix) + ", 0);\n"
                + "INSERT OR REPLACE INTO offlineTrack (type, state, completeTime, newRelativePath, trackName,"
                + " artistName, albumName, size, id, jsonStr) VALUES ('track', 4, " + now + ", " + Q(relativePath) + ", "
                + Q(song.title) + ", " + Q(artist) + ", " + Q(song.album) + ", " + size + ", "
                + Q("track-" + song.musicId) + ", " + Q(wrapper) + ");\nCOMMIT;\n";
            return Run(webdb, sqlite, sql);
        }
    }
}
