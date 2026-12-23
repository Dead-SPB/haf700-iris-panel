# The panel protocol on TCP 9900

## 1. Transport

- The app `com.magic.box` listens on **TCP 9900** (OkSocket, UID 1000). `SRC`
- We do not expose that port: `adb -s 1234567890ABCDEF forward tcp:18888 tcp:9900`, then connect to
  `127.0.0.1:18888`. `TCP`
- Port **18888** is chosen on purpose: the stock MasterPlus+ historically uses `localhost:8888`.
- **One** connection, kept open: live updates (`0x15`) go down the same socket. A second client simply
  displaces the first — that includes our own CLI probes.
- On exit the forward must be removed: `adb forward --remove tcp:18888`.
- No authentication — never raise `adb tcpip`, never publish 9900/18888.

## 2. Frame

```
[cmd:1][80 00 01][body_len:2 BE][body:N]
```

- The fixed header `80 00 01` follows the command byte. `SRC`
- `body_len` is a big-endian uint16, but the panel parses it into a **signed Java short**, so lengths
  above 32767 are dangerous. `SRC`
- An ACK normally comes back in the same shape: `[cmd][80 00 01][len=0000]`.

## 3. Commands

| cmd | Name | Body | ACK | Level |
|---|---|---|---|---|
| `0x12` | apply **and save** a mode | mode body (§4) | yes: `12 80 00 01 00 00` | `TCP`+`SHOT` — redraw is not immediate: still old at 0.5 s, new by 2.5 s |
| `0x15` | live update of the mode | mode body (§4) | **none, do not wait** | `TCP`+`SHOT` — picture changes in ≈1–2 s |
| `0x10` | screen orientation | 1 byte: 1=0°, 2=90°, 3=180°, 4=270° | yes | `01`,`03`,`04` proven by `SHOT`; `02` from donors (`EYE`) |
| `0xFA` | **backlight — our command, absent from stock firmware** | 1 byte level 0…255 (0 = off) | none; verify via the sysfs file | `PREF` |
| `0x19` | get version | empty → 2-byte answer (`00 01`) | yes | `TCP` — and used as our heartbeat every 5 s |
| `0xF0` | query free space | empty → 8 bytes: `00 00 10 00` (4096-byte blocks) + `00 01 34 58` (78936 blocks) = 308 МБ | yes | `TCP`, arithmetic matches `df /data` |
| `0xF1` | list library files | empty → 4-byte BE ids separated by `0x7C`, then ASCII names | yes | `TCP` |
| `0xF2` | delete file | length + name | yes | `SRC`, dangerous |
| `0xF3` | file exists | length + name | yes | `SRC` |
| `0xF5`/`0xF7`/`0xF6` | start download / chunk / flush-close | name header / body + chunk / — | yes | `SRC` — the root-free upload path |
| `0xF4` | play file | ? | ? | `SRC`, no handler found in the APK |
| `0x14` | on-board carousel query | empty body → **silent** | ? | `TCP` (silence), body unknown |
| `0x16`/`0x17` | save / read a blob | 4-char name + blob | yes | `SRC` |
| `0xF8` | LED control / sleep / keep-on | bodies `00`…`03` | **unstable**: ACK at 17:10, silence at 19:18 | `TCP`; no visible effect on the backlight |
| `0x18` | sleep type | not decoded | ? | `SRC` |
| `0xFC` | sync time | not decoded | ? | `SRC`; donors set the clock with `adb shell date -s` (`EYE`) |
| `0xE0` | reset | ? | ? | `SRC` |
| — | screen on/off (not TCP) | `adb shell input keyevent 26` | — | `EYE`+`TCP`: kills and restores the backlight, the picture returns without the start video |

## 4. Mode body (`LcdModeInstruction`)

Same layout for `0x12` and `0x15`. Offsets from the start of the body:

| Off | Size | Field | Note | Level |
|---:|---:|---|---|---|
| 0 | 1 | mode id | §5 | `EYE` |
| 1 | 2 | value, BE int16 | temperatures are two's complement | `EYE` |
| 3 | 2 | ring low threshold | | `EYE` |
| 5 | 2 | ring high threshold | | `EYE` |
| 7 | 1 | scroll | text/logo scrolling (mode 18) | `EYE` |
| 8 | 3 | unused | send zeros | `SRC` |
| 11 | 1 | roundSpeed | any non-zero = medium ring speed | `EYE` |
| 12 | 4 | text colour, BE ARGB | | `EYE` |
| 16 | 1 | text length | ≤ 40 ASCII for mode 18 | `EYE` |
| 17 | N | text | | `EYE` |
| +N | 1 | background state | 3 = stock (colour ignored), 0 = given colour, 1 = violet, 2 = unchanged, 4 = pink, 5 = no ring | `EYE` |
| +1 | 4 | background colour, BE ARGB | used with state 0 | `EYE` |
| +4 | 1 | **image-name length** | background-image mechanism | `SRC`, filled in by us |
| +N | 1 | **media-name length** | media in the frame; file names must be `<epoch>.mp4` | `SHOT` |

**Proven on our panel (`PREF`+`SHOT`):** the stored `currentType` in
`/data/data/com.magic.box/shared_prefs/magic.xml` **is a complete `0x12` frame** — 6 bytes of frame
header plus the 24-byte fixed body, then the name-length byte and the ASCII name. At the time of the
dump the screen showed `CPU 1.50 GHZ`, exactly `mode=1, value=1500` from that blob, which closes the
chain preference → screen. Consequence, enforced in `CurrentTypeCodec.Build`: the fixed part is **24
bytes** and `body_len = 24 + len(media name)`; changing the name **must** recompute `body_len`.

**Key result (mode 17):** a `0x12` frame with `mode=17` and a non-empty media name plays **our** file
without restarting the app — no 27-second start-up video. `SHOT`

## 5. Screen modes

| id | Shows | Value range | Level |
|---|---|---|---|
| 1 | CPU MHz | 0–9990 | `EYE` |
| 2 | GPU MHz | 0–6000 | `EYE` |
| 3 | CPU °C | signed | `EYE` |
| 4 | GPU °C | signed | `EYE` |
| 5 | CPU % | 0–100 (the bitmap scale only exists in 0–100) | `EYE` |
| 6 | GPU % | 0–100 | `EYE` |
| 7 | RAM % | 0–100 | `EYE` |
| 8 | CPU fan RPM | | `EYE` |
| 9–13 | case fans RPM | sensor mapping undefined | `EYE` (mode), `?` (mapping) |
| 14 | ping | | `EYE` |
| 15 | microphone | | `EYE` |
| 16 | clock | value 1 = big digits, 2 = no digits; **12-hour** format | `EYE`+`SHOT` |
| 17 | media | | `EYE` (mode), `SHOT` (name field) |
| 18 | logo / text | ≤ 40 ASCII, 60sp font, `scroll=1` | `EYE` |
| 19 | APM | | `EYE` |

An empty slot is rendered as `--` via mode 18. `SHOT`

## 6. The ring

- The two thresholds select **three coarse speeds** (≈4.5 / 3.5 / 2.5 s per turn); `roundSpeed ≠ 0`
  always gives the middle one. The renderer cannot do proportional speed. `EYE`
- **Degradation:** in long live sessions the ring slows down. Workaround (donor's, confirmed by eye,
  implemented here): send a reset frame — mode 5, value 25 — before the first update and every 10
  minutes. `EYE`, 24-hour confirmation still open.

## 7. What the protocol does **not** give you

- You cannot read the panel's current screen state over the protocol. The only honest sources of truth
  are `screencap` (UI plane only) and your eyes. `SRC`
- A successful `sendall` ≠ accepted ≠ drawn. Always climb the evidence ladder.

## 8. The 27-second trap

`com.magic.box` is HOME. `am force-stop com.magic.box` recreates `SplashActivity`, which plays
`res/raw/start.mp4` for ≈27 s before restoring `currentType`. After `adb reboot` ADB may appear only
when that video has finished. `SRC`+`EYE`
