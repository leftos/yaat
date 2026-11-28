# Notification sounds

Optional cues for the terminal panel. Every file here comes from a Kenney sound pack released under the Creative Commons Zero (CC0 1.0) public-domain dedication; nothing is generated. Credit is not required by the licence; Kenney asks for it as a courtesy.

- **SAY** plays when a pilot transmission is shown as text and not spoken. **Default: `say-soft-tap.wav`**: the only SAY candidate with a naturally soft attack (about 9 ms rise, no click at the start), a dull, non-tonal tap centred near 800 Hz that should stay out of the way at 50 or more plays an hour.
- **WRN** plays when a warning entry appears. **Default: `wrn-low-chime.wav`**: the lowest of the three chimes (falling, about 490 Hz to 330 Hz), with a soft 38 ms swell and no hard transient; noticeable without sounding like an alarm.

| File | Pack | Original file | Source | Licence | Changes |
|---|---|---|---|---|---|
| `say-soft-tap.wav` | Kenney UI Audio | `Audio/rollover5.ogg` | [kenney.nl/assets/ui-audio](https://kenney.nl/assets/ui-audio) | [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) | mono downmix at 44.1 kHz, leading silence trimmed (-50 dBFS, 2 ms kept); trailing silence trimmed (-60 dBFS); 5 ms fade-out; gain -2.5 dB; 16-bit PCM with triangular dither |
| `say-soft-pop.wav` | Kenney Interface Sounds | `Audio/drop_003.ogg` | [kenney.nl/assets/interface-sounds](https://kenney.nl/assets/interface-sounds) | [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) | mono downmix at 44.1 kHz, leading silence trimmed (-50 dBFS, 2 ms kept); 2 ms fade-in to soften the instant onset; ringing tail cut at -46 dBFS (188 ms to 111 ms); 5 ms fade-out; gain -9.6 dB; 16-bit PCM with triangular dither |
| `say-glass-tick.wav` | Kenney Interface Sounds | `Audio/glass_006.ogg` | [kenney.nl/assets/interface-sounds](https://kenney.nl/assets/interface-sounds) | [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) | mono downmix at 44.1 kHz, leading silence trimmed (-50 dBFS, 2 ms kept); 2 ms fade-in to soften the instant onset; trailing silence trimmed (-60 dBFS); 5 ms fade-out; gain -7.3 dB; 16-bit PCM with triangular dither |
| `wrn-low-chime.wav` | Kenney Interface Sounds | `Audio/question_004.ogg` | [kenney.nl/assets/interface-sounds](https://kenney.nl/assets/interface-sounds) | [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) | mono downmix at 44.1 kHz, leading silence trimmed (-50 dBFS, 2 ms kept); trailing silence trimmed (-60 dBFS); 5 ms fade-out; gain -15.5 dB; 16-bit PCM with triangular dither |
| `wrn-mid-chime.wav` | Kenney Interface Sounds | `Audio/question_002.ogg` | [kenney.nl/assets/interface-sounds](https://kenney.nl/assets/interface-sounds) | [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) | mono downmix at 44.1 kHz, leading silence trimmed (-50 dBFS, 2 ms kept); trailing silence trimmed (-60 dBFS); 5 ms fade-out; gain -15.8 dB; 16-bit PCM with triangular dither |
| `wrn-glass-ding.wav` | Kenney Interface Sounds | `Audio/glass_001.ogg` | [kenney.nl/assets/interface-sounds](https://kenney.nl/assets/interface-sounds) | [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) | mono downmix at 44.1 kHz, leading silence trimmed (-50 dBFS, 2 ms kept); 2 ms fade-in to soften the instant onset; trailing silence trimmed (-60 dBFS); 5 ms fade-out; gain -7.5 dB; 16-bit PCM with triangular dither |

## Loudness

Every clip is shorter than the 400 ms EBU R128 gating block, so integrated LUFS reads as silent. The sets are matched instead on maximum momentary loudness (the clip followed by silence, 400 ms window): -30 LUFS for SAY, -27 LUFS for WRN, so a warning sits 3 dB above a SAY cue. No file peaks above -4 dBFS.

| File | Length | Peak (dBFS) | Max momentary (LUFS) |
|---|---|---|---|
| `say-soft-tap.wav` | 109 ms | -4.1 | -30.0 |
| `say-soft-pop.wav` | 111 ms | -7.7 | -30.0 |
| `say-glass-tick.wav` | 73 ms | -8.2 | -30.0 |
| `wrn-low-chime.wav` | 330 ms | -16.4 | -27.0 |
| `wrn-mid-chime.wav` | 330 ms | -16.7 | -27.0 |
| `wrn-glass-ding.wav` | 276 ms | -8.6 | -27.0 |
