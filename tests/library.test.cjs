// Library mode: the fork's own behavior — file by metadata into <library>\<artist>\<album>,
// name the file "<title> - <artist>.<ext>", then clean up the source .ncm.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { spawnSync } = require('node:child_process');
const { fixture } = require('./ncm-fixture.cjs');
const worker = path.resolve('plugin/worker.exe');
const audio = ext => fs.readFileSync(path.join(__dirname, 'fixtures/tone.' + ext));
function setup(t, cleanup = 'delete') {
    const root = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'nbd-library-')));
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    const input = path.join(root, 'VipSongsDownload'), state = path.join(root, 'state'), library = path.join(root, 'library');
    fs.mkdirSync(input);
    // Pin the ledger to a scratch database: without this the worker falls back to the real
    // client database and test rows land in the user's download ledger.
    const webdb = path.join(root, 'webdb.dat');
    const sqlite = path.resolve('plugin/sqlite3.exe');
    const schema = [
        'CREATE TABLE web_offline_track (id VARCHAR(40) NOT NULL, type INT NULL, type_extra BIGINT NULL, track_id BIGINT NULL, detail TEXT NULL, size INT NULL, dfsid BIGINT NULL, bitrate INT NULL, state INT NULL, download_time INT NULL, complete_time INT NULL, source_href TEXT NULL, source_text TEXT NULL, source_extra TEXT NULL, album_id VARCHAR(40) NULL, relative_path TEXT NULL, track_name TEXT NULL, artist_name TEXT NULL, album_name TEXT NULL, id3_state INT DEFAULT 0, real_suffix TEXT DEFAULT "", file_type INT NOT NULL DEFAULT 0, PRIMARY KEY (id))',
        'CREATE TABLE offlineTrack (type VARCHAR(40) NOT NULL DEFAULT "", state BIGINT NULL, completeTime BIGINT NULL, newRelativePath VARCHAR(40) NOT NULL DEFAULT "", trackName VARCHAR(40) NOT NULL DEFAULT "", artistName VARCHAR(40) NOT NULL DEFAULT "", albumName VARCHAR(40) NOT NULL DEFAULT "", size BIGINT NULL, id VARCHAR(40) NOT NULL, jsonStr TEXT NULL, PRIMARY KEY (id))'
    ].join(';\n');
    assert.equal(spawnSync(sqlite, [webdb, schema], { encoding: 'utf8', timeout: 15000 }).status, 0);
    const config = { state, jobs: [], enabled: true, session: 'test', heartbeat: Date.now(), library, cleanup, webdb };
    const control = path.join(root, 'control.json');
    const save = () => fs.writeFileSync(control, JSON.stringify(config)); save();
    const run = () => spawnSync(worker, ['--once', control], { encoding: 'utf8', timeout: 30000, windowsHide: true });
    const job = (name, bytes) => {
        const source = path.join(input, name);
        fs.mkdirSync(path.dirname(source), { recursive: true }); fs.writeFileSync(source, bytes);
        config.jobs.push({ id: 'job-' + (config.jobs.length + 1), source, target: path.join(input, 'unlock', name) }); save();
        return source;
    };
    for (const name of ['worker.exe', 'TagLibSharp.dll']) fs.copyFileSync(path.resolve('plugin', name), path.join(root, name));
    const status = () => JSON.parse(fs.readFileSync(path.join(root, 'status.json')));
    return { root, input, state, library, config, control, save, run, job, status };
}
for (const ext of ['flac', 'mp3', 'm4a']) test('library: ' + ext + ' is filed by metadata and the source is removed at next start', t => {
    const s = setup(t), source = s.job('歌手/歌曲.ncm', fixture(audio(ext)));
    assert.equal(s.run().status, 0, JSON.stringify(s.status()));
    const output = path.join(s.library, '测试歌手', '测试专辑', '合成测试 - 测试歌手.' + ext);
    assert.ok(fs.existsSync(output), output);
    // Deferred cleanup: the source stays for the session (the client's badge reconciles by its
    // path) and is removed at the next client session.
    assert.ok(fs.existsSync(source), 'source NCM kept until the next session');
    assert.equal(s.status().results['job-1'].output, output);
    assert.equal(s.status().results['job-1'].state, 'success');
    // The next session cleans up and reports the job complete from its receipt.
    s.config.session = 'next-session'; s.save();
    assert.equal(s.run().status, 0);
    assert.ok(!fs.existsSync(source), 'source NCM cleaned up at next session');
    assert.equal(s.status().results['job-1'].message, '此下载已完成转换');
});
test('library: songs without metadata fall back to the download-relative folder, still cleaning up', t => {
    const s = setup(t), source = s.job('歌曲.ncm', fixture(audio('mp3'), { metadata: false, cover: Buffer.alloc(0) }));
    assert.equal(s.run().status, 0, JSON.stringify(s.status()));
    assert.ok(fs.existsSync(path.join(s.input, 'unlock', '歌曲.mp3')), 'fallback output');
    assert.ok(fs.existsSync(source), 'source NCM kept until the next session');
    assert.ok(!fs.existsSync(s.library), 'no library folders invented without metadata');
    s.config.session = 'next-session'; s.save();
    assert.equal(s.run().status, 0);
    assert.ok(!fs.existsSync(source), 'source NCM cleaned up at next session');
});
test('library: cleanup mode "keep" leaves the source alone', t => {
    const s = setup(t, 'keep'), source = s.job('歌曲.ncm', fixture(audio('flac')));
    assert.equal(s.run().status, 0, JSON.stringify(s.status()));
    assert.ok(fs.existsSync(source), 'keep mode preserves the source');
    assert.ok(fs.existsSync(path.join(s.library, '测试歌手', '测试专辑', '合成测试 - 测试歌手.flac')));
});
test('library: an existing file is never overwritten, but a re-downloaded untouched file is replaced', t => {
    const s = setup(t, 'keep');
    const dir = path.join(s.library, '测试歌手', '测试专辑'); fs.mkdirSync(dir, { recursive: true });
    fs.writeFileSync(path.join(dir, '合成测试 - 测试歌手.flac'), 'keep');
    const source = s.job('a.ncm', fixture(audio('flac')));
    assert.equal(s.run().status, 0, JSON.stringify(s.status()));
    assert.equal(fs.readFileSync(path.join(dir, '合成测试 - 测试歌手.flac'), 'utf8'), 'keep');
    assert.ok(fs.existsSync(path.join(dir, '合成测试 - 测试歌手 (2).flac')));
    // Re-downloading the same song refreshes the file this plugin wrote, never stacking "(3)".
    fs.writeFileSync(source, fixture(audio('flac')));
    assert.equal(s.run().status, 0);
    assert.ok(!fs.existsSync(path.join(dir, '合成测试 - 测试歌手 (3).flac')));
    assert.ok(fs.readFileSync(path.join(dir, '合成测试 - 测试歌手 (2).flac')).length > 1000);
});
