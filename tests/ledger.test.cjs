// Download ledger: the client marks a song "downloaded" from rows in Library\webdb.dat, so
// library mode writes a row pointing at the filed audio after the source .ncm is gone.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { spawnSync } = require('node:child_process');
const { fixture } = require('./ncm-fixture.cjs');
const worker = path.resolve('plugin/worker.exe');
const sqlite = path.resolve('plugin/sqlite3.exe');
const audio = ext => fs.readFileSync(path.join(__dirname, 'fixtures/tone.' + ext));
// The real client's schema (Library\webdb.dat), trimmed to the columns the worker writes.
const schema = [
    'CREATE TABLE web_offline_track (id VARCHAR(40) NOT NULL, type INT NULL, type_extra BIGINT NULL, track_id BIGINT NULL, detail TEXT NULL, size INT NULL, dfsid BIGINT NULL, bitrate INT NULL, state INT NULL, download_time INT NULL, complete_time INT NULL, source_href TEXT NULL, source_text TEXT NULL, source_extra TEXT NULL, album_id VARCHAR(40) NULL, relative_path TEXT NULL, track_name TEXT NULL, artist_name TEXT NULL, album_name TEXT NULL, id3_state INT DEFAULT 0, real_suffix TEXT DEFAULT "", file_type INT NOT NULL DEFAULT 0, PRIMARY KEY (id))',
    'CREATE TABLE offlineTrack (type VARCHAR(40) NOT NULL DEFAULT "", state BIGINT NULL, completeTime BIGINT NULL, newRelativePath VARCHAR(40) NOT NULL DEFAULT "", trackName VARCHAR(40) NOT NULL DEFAULT "", artistName VARCHAR(40) NOT NULL DEFAULT "", albumName VARCHAR(40) NOT NULL DEFAULT "", size BIGINT NULL, id VARCHAR(40) NOT NULL, jsonStr TEXT NULL, PRIMARY KEY (id))'
].join(';\n');
function setup(t) {
    const root = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'nbd-ledger-')));
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    const input = path.join(root, 'VipSongsDownload'), state = path.join(root, 'state'), library = path.join(root, 'library');
    fs.mkdirSync(input);
    const webdb = path.join(root, 'webdb.dat');
    assert.equal(spawnSync(sqlite, [webdb, schema], { encoding: 'utf8', timeout: 15000 }).status, 0);
    const config = { state, jobs: [], enabled: true, session: 'test', heartbeat: Date.now(), library, cleanup: 'delete', webdb };
    const control = path.join(root, 'control.json');
    const save = () => fs.writeFileSync(control, JSON.stringify(config)); save();
    const run = () => spawnSync(worker, ['--once', control], { encoding: 'utf8', timeout: 30000, windowsHide: true });
    const job = (name, bytes) => {
        const source = path.join(input, name);
        fs.mkdirSync(path.dirname(source), { recursive: true }); fs.writeFileSync(source, bytes);
        config.jobs.push({ id: 'job-' + (config.jobs.length + 1), source, target: path.join(input, 'unlock', name) }); save();
        return source;
    };
    for (const name of ['worker.exe', 'TagLibSharp.dll', 'sqlite3.exe']) fs.copyFileSync(path.resolve('plugin', name), path.join(root, name));
    const query = sql => spawnSync(path.join(root, 'sqlite3.exe'), [webdb, sql], { encoding: 'utf8', timeout: 15000 }).stdout.trim();
    const status = () => JSON.parse(fs.readFileSync(path.join(root, 'status.json')));
    return { root, input, library, webdb, config, control, save, run, job, query, status };
}
test('解密归档后把歌曲记入客户端下载账本', t => {
    const s = setup(t);
    s.job('song.ncm', fixture(audio('mp3')));
    assert.equal(s.run().status, 0);
    const rel = ['library', '测试歌手', '测试专辑', '合成测试 - 测试歌手.mp3'].join(path.sep);
    const size = fs.statSync(path.join(s.root, rel)).size;
    assert.equal(s.query('SELECT track_id, relative_path, real_suffix, size, state FROM web_offline_track'),
        ['1234567', rel, 'mp3', size, 4].join('|'));
    assert.equal(s.query('SELECT id, state, newRelativePath FROM offlineTrack'),
        ['track-1234567', 4, rel].join('|'));
});
test('歌名里的单引号不会破坏记账', t => {
    const s = setup(t);
    s.job('song.ncm', fixture(audio('mp3'), { musicName: "引'号 合成" }));
    assert.equal(s.run().status, 0);
    assert.equal(s.query('SELECT track_name, artist_name, relative_path FROM web_offline_track'),
        "引'号 合成|测试歌手|" + ['library', '测试歌手', '测试专辑', "引'号 合成 - 测试歌手.mp3"].join(path.sep));
    assert.match(s.query('SELECT jsonStr FROM offlineTrack'), /引(\\u0027|')号 合成/);
});
test('账本不可写时转换照常完成并提示', t => {
    const s = setup(t);
    s.config.webdb = path.join(s.root, '不存在', 'webdb.dat');
    s.job('song.ncm', fixture(audio('mp3')));
    assert.equal(s.run().status, 0);
    assert.equal(s.status().results['job-1'].state, 'success');
    assert.match(s.status().results['job-1'].warning, /账本/);
});
test('复用 web_track 缓存的封面、专辑号与 privilege 写进账本卡片', t => {
    const s = setup(t);
    const card = JSON.stringify({ id: 1234567, name: '合成测试', artists: [{ name: '测试歌手', id: 1 }], album: { id: 6, name: '测试专辑', picId: 'p1', picUrl: 'http://img/x.jpg' }, duration: 1234, privilege: { flag: 260 } });
    assert.equal(s.query('CREATE TABLE web_track (tid INTEGER NOT NULL, version INTEGER NOT NULL DEFAULT 0, track TEXT NOT NULL DEFAULT "", PRIMARY KEY (tid))'), '');
    assert.equal(s.query("INSERT INTO web_track (tid, version, track) VALUES (1234567, 0, '" + card.replace(/'/g, "''") + "')"), '');
    s.job('song.ncm', fixture(audio('mp3')));
    assert.equal(s.run().status, 0);
    const jsonStr = s.query('SELECT jsonStr FROM offlineTrack');
    assert.match(jsonStr, /"picUrl":"http:\/\/img\/x\.jpg"/);
    assert.match(jsonStr, /"albumId":"album6"/);
    assert.match(jsonStr, /"privilege":\{"flag":260\}/);
    assert.match(jsonStr, /"duration":1234/);
});
