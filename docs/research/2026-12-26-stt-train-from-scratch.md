# Could a speech model trained from scratch beat YAAT's current STT?

Date: 2026-12-26. Question: would a speech model trained from scratch, or a small model trained or distilled for ATC, beat the shipped model offline on a CPU-only laptop? It revisits the YAAT-343 ruling (2026-10-30): "No model trained from scratch. We have no data for it, and fine-tuning covers the same need."

Sources are the primary pages named beside each figure, fetched on the date above (arXiv abstracts through the arXiv API, Hugging Face cards as raw README files, the TartanAviation README from GitHub). Only abstracts were read for the papers; a figure that would need the paper body is marked **unverified**. Anything not confirmed on a primary page is marked **unverified**.

## Baseline being beaten

From the repo (`src/Yaat.Client/Speech/stt-reference.json`, [2026-10-31-stt-context-layer.md](2026-10-31-stt-context-layer.md), [2026-10-30-stt-model-bakeoff.md](2026-10-30-stt-model-bakeoff.md)):

- Shipped Accurate mode, rasr-parakeet v2 fp32 (a Parakeet-TDT 0.6B fine-tune, US ATC): owner WER 28.4%, callsign recall 36.2% on the 43 owner-checked clips of the 106-clip `liveatc-us` set. Fast mode: 29.6% / 31.5%. The int8 export: 42.1% / 25.2% (Accurate), 42.9% / 22.0% (Fast).
- CPU cost on a Ryzen 7 7800X3D desktop: p50 324 ms with 2.8 GB RAM for rasr in the bake-off; about 1 GB of RAM as int8. Laptop figures were not measured (**unmeasured**).
- Gemini Argon scores 15.9% owner WER by `--corpus-wer`, but even with Argon's transcripts callsign recall is only 44.9% (context-layer note). So the decoder, not the recognizer, caps callsign recall today.
- rasr's weights carry the Llama 3.2 Community License (bake-off table), not MIT. The best MIT local model was the qenneth Parakeet v3 ATC fine-tune at 45.9% owner WER.

## 1. Public ATC speech corpora

| Corpus | Hours | Region / accents | Transcripts | Licence | Usable for weights shipped in an MIT app? | Source |
| --- | --- | --- | --- | --- | --- | --- |
| ATCO2-test-set-1h | 1 h | Europe (non-native English) | manual, with callsign/command/value tags | "ATCO2-ASRdataset-v1_beta End-User Data Agreement", research use | No: research-only agreement | https://arxiv.org/abs/2211.04054, https://huggingface.co/datasets/Jzuluaga/atco2_corpus_1h |
| ATCO2-test-set (full) | 4 h | Europe | manual | ELRA S0484; EUR 1,000 academic / 5,000 commercial (non-commercial END USER), EUR 5,000 VAR | Only under the paid commercial VAR licence | https://arxiv.org/abs/2211.04054, https://catalogue.elra.info/en-us/repository/browse/ELRA-S0484/ |
| ATCO2-PL-set | 5,281 h | Europe | pseudo-labels from an in-domain recognizer, with SNR and English-detection scores | ELRA, paid as above | Only under the commercial licence; labels are machine output | https://arxiv.org/abs/2211.04054 |
| UWB-ATCC | 20 h (11,291 train / 2,822 test segments) | Czech airspace, heavily accented | manual, speaker role tagged | CC BY-NC-SA 4.0 | See below: NC and share-alike | https://huggingface.co/datasets/Jzuluaga/uwb_atcc |
| ATCOSIM | 10 h, 10,078 utterances | 10 non-native controllers, simulation, close-talk headset (clean, not radio) | orthographic, manual | "provided free of charge"; licence terms not found on the page (**unverified**) | Unclear until the terms are read | https://www.spsc.tugraz.at/databases-and-tools/atcosim-air-traffic-control-simulation-speech-corpus.html |
| LDC ATC0 (LDC94S14A) | ~70 h | US: DFW, BOS, DCA, early 1990s | full manual transcripts with times | LDC User Agreement; $1,150 non-member | Depends on the LDC agreement; LDC licences generally restrict distribution of the data, and whether trained weights may ship is not stated on the catalogue page (**unverified**) | https://catalog.ldc.upenn.edu/LDC94S14A |
| TartanAviation speech | ~3,374 h | US: KAGC and KBTP (Pittsburgh area GA fields), 2020-2023 | none: each clip has a metadata `.txt`, not a transcript | CC BY 4.0 (data), "any purpose, including commercial use" with credit | Yes, with attribution; but it is untranscribed, so usable only for self-supervised or pseudo-labelled training | https://arxiv.org/abs/2403.03372, https://github.com/castacks/TartanAviation |
| CABank English ATC | 20 recordings (hours not stated) | US: KLAX, KEWR tower | manual CHAT | TalkBank rules; licence text **unverified** (TalkBank is usually CC BY-NC-SA) | Probably not (NC) | https://ca.talkbank.org/access/ATC.html |
| jacktol/ATC-ASR-Dataset | 6,497 / 812 / 813 segments | UWB-ATCC + ATCO2 1 h, i.e. European | manual (inherited) | no licence on the card; inherits CC BY-NC-SA and the ATCO2 research agreement | No | https://huggingface.co/datasets/jacktol/ATC-ASR-Dataset |
| MALORCA, HIWIRE | not checked | Europe (Prague / Vienna approach; HIWIRE is read cockpit speech) | | not checked (**unverified**); MALORCA data was project-internal as far as known | | |
| LiveATC | | US and world | none | personal non-commercial use, no robots | No (see [2026-10-23-atc-speech-corpora.md](2026-10-23-atc-speech-corpora.md)) | https://www.liveatc.net/legal/ |

What NC and share-alike mean for shipped weights. Whether model weights are an "adapted material" of their training data under CC BY-NC-SA is legally unsettled (**unverified**; no court ruling was found).

The conservative reading treats them as derived: then the NC term bars no one from a free app, but binds every downstream user (an MIT licence promises them commercial use it cannot give), and SA would require the weights under CC BY-NC-SA, not MIT. A research-only agreement (ATCO2 free set) does not cover distribution at all. So, conservatively, only TartanAviation (CC BY 4.0), US government material, and data YAAT records itself can feed weights shipped under MIT.

The data gap is the core finding: there is no public, US, manually transcribed radio corpus with a licence that clearly permits shipping weights. The only large US set (TartanAviation) has no transcripts, and the only transcribed US set (ATC0) is 30 years old and paid.

## 2. Published ATC ASR results: from scratch vs fine-tuned

- Hybrid models trained from scratch vs fine-tuned wav2vec2 / XLS-R: "Relative word error rate (WER) reductions between 20% to 40% are obtained in comparison to hybrid-based ASR baselines by only fine-tuning E2E acoustic models with a smaller fraction of labeled data", on ATC sets at 5-20 dB SNR (Zuluaga-Gomez et al. 2022, https://arxiv.org/abs/2203.16822).
- The released XLS-R 300M fine-tune on UWB-ATCC + ATCOSIM: 24.96% WER on UWB-ATCC test (17.9% with an LM) and 4.09% on ATCOSIM test (2.53% with LM); Apache 2.0, but trained on CC BY-NC-SA data (https://huggingface.co/Jzuluaga/wav2vec2-xls-r-300m-en-atc-uwb-atcc-and-atcosim). The gap between clean simulator speech and real radio is the point: radio is what YAAT hears.
- Whisper medium.en fine-tuned on UWB-ATCC + ATCO2 1 h: 15.08% WER against 94.59% for the stock model on its own test split; a large-v3 fine-tune reports 6.5%; card licence MIT (https://huggingface.co/jacktol/whisper-medium.en-fine-tuned-for-ATC). On YAAT's US clips these European-trained fine-tunes scored about 50% owner WER (bake-off), which shows how badly in-domain European test scores transfer to US radio.
- distil-Whisper with LoRA on LDC ATC0 (US, ~70 h): 3.86% mean WER over five folds (https://arxiv.org/abs/2503.22692). Cross-validation inside one corpus from three airports and one era; not comparable with an unseen-airport test (**unverified** whether folds were split by recording).
- BEARD (self-supervised adaptation of Whisper's encoder on ~5,000 h of untranscribed ATCO2 audio, then 2 h of transcribed fine-tuning): 12% relative improvement over the plain fine-tune (https://arxiv.org/abs/2510.24570). This is the published route for using a large untranscribed set like TartanAviation.
- Callsigns: contextual semi-supervised learning with surveillance data reduces callsign error (https://arxiv.org/abs/2104.03643; figures in the paper body, **unverified**). The KDAB study reports full callsign preservation of 79 of 133 transmissions after real-data adaptation of Whisper large-v3 (https://arxiv.org/abs/2611.35366).
- No published ATC result was found where a model trained from scratch beats a fine-tuned pretrained model on real radio audio. Every recent paper above starts from a pretrained model.

## 3. Synthetic ATC speech for training

- Synthetic Audio Generation Framework (TTS, voice conversion, accent conversion, channel simulation): fine-tuning Whisper "with either synthetic data alone, or a mix of real and synthetic data, significantly improves the word error rate over out-of-the-box and real data only baselines" on ATCO2 (https://arxiv.org/abs/2606.21340; figures in the paper body, **unverified**).
- KDAB (US, Daytona Beach): real-data adaptation took Whisper large-v3 from 66.84% to 26.09% WER on 145 real test transmissions; adding 288 synthetic examples (30% of the mix) gave 21.88% in one run, but over five seeds the gain was only 0.875 points mean, better in three of five pairs, and full callsign preservation fell from 79 to 76 of 133 (https://arxiv.org/abs/2611.35366).
- Reading: synthetic speech helps as a supplement to real data and for vocabulary coverage; the evidence that it moves callsign accuracy on real radio is weak or negative. No paper was found that trains a usable ATC recognizer on synthetic speech alone from scratch. YAAT's own Piper ouroboros corpus ([2026-09-28-atc-ouroboros-baseline.md](2026-09-28-atc-ouroboros-baseline.md)) is controller-voice TTS, the easy side of the problem.

## 4. Model size vs CPU latency

- YAAT's own measurement is the most comparable: 0.6B Parakeet-family models decode a clip at p50 246-324 ms on a desktop CPU (int8 about 250 ms, 1 GB RAM; fp32 about 300-324 ms, 2.8 GB) (bake-off). A laptop CPU is plausibly 2-3x slower (**unmeasured**), which still fits under 1 s for fp32.
- Smaller families exist: Moonshine tiny is 27M and base 61M parameters (https://huggingface.co/UsefulSensors/moonshine), with "a 5x reduction in compute" against Whisper tiny.en on a 10 s segment at no WER loss on standard sets (https://arxiv.org/abs/2410.15608). Their ATC WER is unpublished (**unverified**).
- So latency is not the constraint: a 0.6B model already meets 1 s. A smaller model would buy RAM and download size (the 2.55 GB download), not accuracy. YAAT's int8 result (28.4% to 42.1%) shows the cheap shrink costs a lot of accuracy on this model; that is a quantization-export problem worth its own look, not an argument for training from scratch.

## 5. Recommendation

Training from scratch is not credibly better for YAAT's case. A from-scratch model needs thousands of hours of transcribed in-domain speech; the public US transcribed supply is ATC0's ~70 h (paid, 1990s, distribution terms unverified), and everything else large is European, non-commercial, pseudo-labelled or untranscribed.

Every published ATC result reviewed starts from a pretrained model, and the 2022 benchmark shows fine-tuning beating from-scratch hybrids by 20-40% relative with less labelled data. The YAAT-343 ruling stands on the evidence, with one refinement: TartanAviation's 3,374 h of CC BY 4.0 US audio makes **self-supervised adaptation plus pseudo-labelling** (BEARD-style) a real option that did not need from-scratch training.

It also would not address the measured bottleneck: with Argon's 15.9% WER transcripts, callsign recall is still 44.9%, so most of the callsign gap is in the decoder.

Second point: the shipped rasr weights are Llama 3.2 Community, not MIT. If a licence-clean replacement is a goal, the path is a fine-tune of an MIT/Apache/CC-BY base (Parakeet-TDT 0.6B v2/v3 is CC BY 4.0) on licence-clean data, not a new architecture.

### Cheapest deciding experiment

Pseudo-label TartanAviation and fine-tune Parakeet-TDT 0.6B v2 (CC BY 4.0) on it.

- **Data:** 100-300 h of TartanAviation KAGC/KBTP clips (CC BY 4.0), pseudo-labelled by Argon or by rasr fp32 beam, filtered by agreement between the two (keep clips where both agree within a WER threshold), plus Piper synthetic controller phrases for vocabulary not heard at those two fields, capped near 30% of the mix as in the KDAB study. No LiveATC audio in training; the 43 owner clips stay evaluation only, which also keeps the test unseen (KSFO/KOAK vs KAGC/KBTP).
- **Compute:** one GPU (the RTX 4090) for a NeMo fine-tune, estimated at one to two days for a few hundred hours (**unverified** estimate); labelling by Argon costs API usage proportional to the hours, so start with 100 h.
- **Measure:** `--corpus-wer --slots` on the 43 owner clips, fp32 and int8, CPU, Fast and Accurate.
- **Success threshold:** owner WER at or below 28.4% and callsign recall at or above 36.2% (the shipped Accurate figures) in fp32, with a licence-clean base and data; a stronger win is beating rasr by 3 points of owner WER, the bake-off's stated scorer noise (±3 points). If the result is above 31.4% owner WER, data quality and not model choice is the limit, and no from-scratch effort would do better with less data.
- **Kill criterion for from-scratch:** if this pseudo-labelled fine-tune cannot reach rasr, a from-scratch model on the same data cannot either; drop the idea. If it beats rasr, that model ships, and from-scratch is still unnecessary.

## References

- ATCO2 corpus paper: https://arxiv.org/abs/2211.04054
- ATCO2 1 h on HF: https://huggingface.co/datasets/Jzuluaga/atco2_corpus_1h
- ELRA-S0484: https://catalogue.elra.info/en-us/repository/browse/ELRA-S0484/
- UWB-ATCC card: https://huggingface.co/datasets/Jzuluaga/uwb_atcc
- ATCOSIM: https://www.spsc.tugraz.at/databases-and-tools/atcosim-air-traffic-control-simulation-speech-corpus.html
- LDC ATC0: https://catalog.ldc.upenn.edu/LDC94S14A
- TartanAviation paper: https://arxiv.org/abs/2403.03372; README and licence: https://github.com/castacks/TartanAviation
- CABank ATC: https://ca.talkbank.org/access/ATC.html
- jacktol ATC dataset: https://huggingface.co/datasets/jacktol/ATC-ASR-Dataset; model: https://huggingface.co/jacktol/whisper-medium.en-fine-tuned-for-ATC
- wav2vec2 on ATC benchmark: https://arxiv.org/abs/2203.16822; model: https://huggingface.co/Jzuluaga/wav2vec2-xls-r-300m-en-atc-uwb-atcc-and-atcosim
- distil-Whisper LoRA on ATC0: https://arxiv.org/abs/2503.22692
- BEARD: https://arxiv.org/abs/2510.24570
- Contextual semi-supervised learning: https://arxiv.org/abs/2104.03643
- Synthetic audio framework: https://arxiv.org/abs/2606.21340
- KDAB synthetic augmentation: https://arxiv.org/abs/2611.35366
- Moonshine: https://arxiv.org/abs/2410.15608, https://huggingface.co/UsefulSensors/moonshine
- LiveATC terms: https://www.liveatc.net/legal/
