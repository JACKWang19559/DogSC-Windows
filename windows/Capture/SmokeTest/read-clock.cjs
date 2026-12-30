// node read-clock.cjs <clock-test-output-folder>
// Read the 24-bit millisecond timestamp drawn by ClockTest from each frame.
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const folder = process.argv[2];
const movie = path.join(folder, 'video.mp4');
const callbacks = fs.readFileSync(path.join(folder, 'frames.csv'), 'utf8').trim().split(/\r?\n/);
const packets = execFileSync('ffprobe', ['-v', 'error', '-select_streams', 'v:0', '-show_entries',
  'packet=pts_time', '-of', 'csv=p=0', movie], { maxBuffer: 2 ** 24 });
const pts = packets.toString().trim().split(/\r?\n/).map(Number).sort((a, b) => a - b);
const pixels = execFileSync('ffmpeg', ['-v', 'error', '-i', movie, '-vf',
  'crop=1920:100:0:400,scale=24:1:flags=area,format=gray',
  '-fps_mode', 'passthrough', '-f', 'rawvideo', '-'], { maxBuffer: 2 ** 24 });
if (pixels.length !== 24 * pts.length) throw new Error('Unexpected frame count');
let records = pts.map((ptsTime, i) => {
  let visibleMs = 0;
  for (let bit = 0; bit < 24; bit++) visibleMs += (pixels[i * 24 + bit] > 128) << bit;
  const mediaMs = Math.round((ptsTime - pts[0]) * 1000);
  return { i, mediaMs, visibleMs, driftMs: visibleMs - mediaMs };
});
const idle = process.argv.includes('--idle');
if (idle) {
  console.log('First refresh after 200s idle:', records.find(t => t.visibleMs >= 210000));
}
const live = idle ? records.filter(t => t.mediaMs < 9500 || t.visibleMs >= 210000) : records;
const deltas = live.map(t => Math.abs(t.driftMs)).sort((a, b) => a - b);
const percentile = p => deltas[Math.floor((deltas.length - 1) * p)];
console.log({ callbacks: callbacks.length, frames: pts.length, lastCallback: callbacks.at(-1),
  medianMs: percentile(.5), p95Ms: percentile(.95), p99Ms: percentile(.99), maximumMs: deltas.at(-1) });
console.table(live.filter((frame, i) => i % (live.length < 1000 ? 90 : 900) === 0 || i === live.length - 1));
