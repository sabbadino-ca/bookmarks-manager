// Makes the PNG icons of the PWA (no image library needed): a white bookmark on a blue square.
// Usage: node tools/make-icons.mjs <output directory>
import { writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { deflateSync } from 'node:zlib'

const outDir = process.argv[2] ?? '.'
const blue = [0x1c, 0x7e, 0xd6], white = [0xff, 0xff, 0xff]

function crc32(buf) {
  let c, crc = 0xffffffff
  for (const b of buf) {
    c = (crc ^ b) & 0xff
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1
    crc = (crc >>> 8) ^ c
  }
  return (crc ^ 0xffffffff) >>> 0
}

function chunk(type, data) {
  const len = Buffer.alloc(4); len.writeUInt32BE(data.length)
  const td = Buffer.concat([Buffer.from(type), data])
  const crc = Buffer.alloc(4); crc.writeUInt32BE(crc32(td))
  return Buffer.concat([len, td, crc])
}

// Inside the bookmark shape? Coordinates in a 64x64 design (same as favicon.svg), scaled by `inset`.
function isBookmark(x, y, size, inset) {
  const s = 64 / (size * (1 - 2 * inset)), o = size * inset
  const u = (x - o) * s, v = (y - o) * s
  if (u < 18 || u > 46 || v < 12 || v > 52) return false
  if (v <= 43) return true
  const half = (u < 32 ? u - 18 : 46 - u) // distance from the side
  return v <= 52 - (9 * half) / 14 // V-shaped notch at the bottom
}

function png(size, { inset = 0, rounded = true } = {}) {
  const radius = rounded ? size * 0.22 : 0
  const rows = []
  for (let y = 0; y < size; y++) {
    const row = Buffer.alloc(1 + size * 4)
    for (let x = 0; x < size; x++) {
      const dx = Math.max(radius - x, 0, x - (size - 1 - radius)), dy = Math.max(radius - y, 0, y - (size - 1 - radius))
      const inside = dx * dx + dy * dy <= radius * radius || radius === 0
      const color = isBookmark(x + 0.5, y + 0.5, size, inset) ? white : blue
      row.set([...color, inside ? 255 : 0], 1 + x * 4)
    }
    rows.push(row)
  }
  const ihdr = Buffer.alloc(13)
  ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4); ihdr[8] = 8; ihdr[9] = 6
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', ihdr), chunk('IDAT', deflateSync(Buffer.concat(rows))), chunk('IEND', Buffer.alloc(0)),
  ])
}

writeFileSync(join(outDir, 'pwa-192.png'), png(192))
writeFileSync(join(outDir, 'pwa-512.png'), png(512))
writeFileSync(join(outDir, 'pwa-512-maskable.png'), png(512, { inset: 0.12, rounded: false }))
writeFileSync(join(outDir, 'apple-touch-icon.png'), png(180, { rounded: false }))
console.log('Icons written to', outDir)
