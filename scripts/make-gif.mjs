// Turns the PNG frames from DemoRecording into the README animation.
// Usage: node scripts/make-gif.mjs <framesDir> <out.gif> [width=640] [delayMs=200]
import { readdirSync, readFileSync, writeFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { PNG } from "pngjs";
import gifenc from "gifenc";

const { GIFEncoder, quantize, applyPalette } = gifenc;
const [framesDir, out, widthArg = "640", delayArg = "200"] = process.argv.slice(2);
if (!framesDir || !out) {
  console.error("Usage: node scripts/make-gif.mjs <framesDir> <out.gif> [width] [delayMs]");
  process.exit(1);
}
const targetWidth = Number(widthArg);
const delay = Number(delayArg);

/** Box-filter downscale of RGBA pixels. */
function downscale(src, sw, sh, tw) {
  const th = Math.round((sh * tw) / sw);
  const dst = new Uint8Array(tw * th * 4);
  const sx = sw / tw;
  const sy = sh / th;
  for (let y = 0; y < th; y++) {
    const y0 = Math.floor(y * sy);
    const y1 = Math.max(y0 + 1, Math.floor((y + 1) * sy));
    for (let x = 0; x < tw; x++) {
      const x0 = Math.floor(x * sx);
      const x1 = Math.max(x0 + 1, Math.floor((x + 1) * sx));
      const sum = [0, 0, 0, 0];
      let n = 0;
      for (let yy = y0; yy < y1; yy++) {
        for (let xx = x0; xx < x1; xx++) {
          const i = (yy * sw + xx) * 4;
          for (let c = 0; c < 4; c++) sum[c] += src[i + c];
          n++;
        }
      }
      const o = (y * tw + x) * 4;
      for (let c = 0; c < 4; c++) dst[o + c] = Math.round(sum[c] / n);
    }
  }
  return { data: dst, width: tw, height: th };
}

const files = readdirSync(framesDir).filter((f) => f.endsWith(".png")).sort();
if (files.length === 0) {
  console.error(`No PNG frames in ${framesDir}`);
  process.exit(1);
}

const gif = GIFEncoder();
for (const file of files) {
  const png = PNG.sync.read(readFileSync(join(framesDir, file)));
  const frame = downscale(png.data, png.width, png.height, targetWidth);
  const palette = quantize(frame.data, 256);
  const index = applyPalette(frame.data, palette);
  gif.writeFrame(index, frame.width, frame.height, { palette, delay });
}
gif.finish();
writeFileSync(out, gif.bytes());
console.log(`${files.length} frames -> ${out} (${(statSync(out).size / 1024 / 1024).toFixed(2)} MB)`);
