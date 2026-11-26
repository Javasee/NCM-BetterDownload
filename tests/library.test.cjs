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
    const config = { state, jobs: [], enabled: true, session: 'test', heartbeat: Date.now(), library, cleanup };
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
for (const ext of ['flac', 'mp3', 'm4a']) test('library: ' + ext + ' is filed by metadata and the source is removed', t => {
    const s = setup(t), source = s.job('歌手/歌曲.ncm', fixture(audio(ext)));
    assert.equal(s.run().status, 0, JSON.stringify(s.status()));
    const output = path.join(s.library, '测试歌手', '测试专辑', '合成测试 - 测试歌手.' + ext);
    assert.ok(fs.existsSync(output), output);
    assert.ok(!fs.existsSync(source), 'source NCM cleaned up');
    assert.equal(s.status().results['job-1'].output, output);
    assert.equal(s.status().results['job-1'].state, 'success');
    // Running again converts nothing new: the source is gone and the receipt is complete.
    assert.equal(s.run().status, 0);
    assert.equal(s.status().results['job-1'].message, '此下载已完成转换');
});
test('library: songs without metadata fall back to the download-relative folder, still cleaning up', t => {
    const s = setup(t), source = s.job('歌曲.ncm', fixture(audio('mp3'), { metadata: false, cover: Buffer.alloc(0) }));
    assert.equal(s.run().status, 0, JSON.stringify(s.status()));
    assert.ok(fs.existsSync(path.join(s.input, 'unlock', '歌曲.mp3')), 'fallback output');
    assert.ok(!fs.existsSync(source), 'source NCM cleaned up even on the fallback route');
    assert.ok(!fs.existsSync(s.library), 'no library folders invented without metadata');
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
