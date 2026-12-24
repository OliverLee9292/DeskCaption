# Benchmarks

How good and how fast the captions are, measured with the code that users run and with public recordings. Everybody can repeat it.

- [Results](#results)
- [What they mean](#what-they-mean)
- [How it is measured](#how-it-is-measured)
- [Repeat it, or add your PC](#repeat-it-or-add-your-pc)
- [When a model changes](#when-a-model-changes)

## Results

<!-- results -->

### Intel Core Ultra 7 265K, 63 GB memory

Graphics: NVIDIA GeForce RTX 5080, Intel(R) Graphics. Windows 11 (build 26100). Measured 2026-12-24.

**Speech.** Errors in percent, lower is better. In brackets the 95 % interval.

| Model | Runs on | English (WER) | Korean (CER) | Japanese (CER) | Chinese (CER) | One sentence, median (95th) | Faster than speech |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Cohere Transcribe 2 Nano | processor | 4.5 (3.1–6.1) | 2.9 (1.6–4.3) | 5.3 (3.3–7.5) | 9.4 (5.4–14.0) | 0.50 s (1.0 s) | 21× |
| Whisper small | processor | 6.4 (4.5–8.3) | 7.4 (5.0–10.4) | 14.0 (11.2–17.1) | 21.8 (16.1–27.8) | 0.88 s (1.0 s) | 13× |
| Cohere Transcribe 2 Nano | Intel(R) Graphics | 4.5 (3.1–6.1) | 2.8 (1.5–4.2) | 5.2 (3.2–7.5) | 9.4 (5.4–13.9) | 0.58 s (1.1 s) | 18× |
| Whisper small (server) | processor | 6.5 (4.8–8.2) | 6.3 (4.9–8.0) | 13.6 (10.8–16.7) | 19.6 (14.8–24.5) | 1.2 s (1.5 s) | 9× |
| Whisper large-v3-turbo (server) | processor | 4.9 (3.5–6.3) | 3.0 (1.9–4.4) | 4.8 (3.4–6.5) | 9.6 (5.7–14.1) | 3.7 s (4.4 s) | 3× |
| Whisper large-v3-turbo (server) | NVIDIA GeForce RTX 5080 | 4.6 (3.2–6.0) | 3.1 (1.9–4.5) | 4.6 (3.2–6.3) | 9.4 (5.4–14.1) | 0.17 s (0.27 s) | 61× |
| Whisper small (server) | NVIDIA GeForce RTX 5080 | 6.3 (4.6–8.1) | 5.8 (4.4–7.5) | 12.8 (10.3–15.6) | 19.9 (14.8–25.1) | 0.22 s (0.36 s) | 50× |

**Translation.** chrF from 0 to 100, higher is better. In brackets the 95 % interval.

| Model | Runs on | English to Korean | Japanese to Korean | Chinese to Korean | Korean to English | One sentence, median (95th) |
| --- | --- | --- | --- | --- | --- | --- |
| Hy-MT3 1.8B | processor | 36.2 (33.8–39.3) | 30.8 (28.4–33.7) | 28.2 (26.2–30.2) | 57.6 (55.2–60.1) | 1.1 s (2.1 s) |
| Hy-MT3 1.8B | Intel(R) Graphics | 36.1 (33.7–39.3) | 30.8 (28.4–33.8) | 28.1 (26.0–30.1) | 57.3 (54.9–59.8) | 2.0 s (3.5 s) |
| Gemma 4 E4B (server) | processor | 39.4 (36.4–42.6) | 32.1 (29.4–34.6) | 29.7 (27.5–32.0) | 58.9 (56.5–61.7) | 2.5 s (4.8 s) |
| Hy-MT3 1.8B (server) | processor | 36.2 (33.8–39.3) | 30.8 (28.4–33.7) | 28.2 (26.2–30.2) | 57.2 (54.9–59.7) | 1.1 s (2.0 s) |
| Gemma 4 E4B (server) | NVIDIA GeForce RTX 5080 | 41.1 (38.1–44.2) | 32.4 (30.1–35.2) | 30.1 (27.8–32.1) | 59.9 (57.6–62.5) | 0.25 s (0.44 s) |
| Hy-MT3 1.8B (server) | NVIDIA GeForce RTX 5080 | 36.3 (33.8–39.5) | 30.7 (28.2–33.5) | 28.1 (26.1–30.0) | 57.2 (54.7–59.8) | 0.12 s (0.22 s) |

**Live.** Speech played in real time through the whole app: from the end of a sentence to the text in the window.

| Models | Runs on | Text, median (95th) | Translation, median (95th) | Memory of the models |
| --- | --- | --- | --- | --- |
| Cohere Transcribe 2 Nano, Hy-MT3 1.8B | processor | 0.72 s (0.85 s) | 1.8 s (3.1 s) | 2.6 GB |
| Cohere Transcribe 2 Nano, Hy-MT3 1.8B | Intel(R) Graphics | 0.83 s (0.94 s) | 2.8 s (5.4 s) |  |

<!-- end of results -->

## What they mean

- **Speech.** WER is the share of wrong, missing or added words, CER the same for characters. Korean, Japanese and Chinese are counted by character,
  because spaces between words are free or missing there. So the columns cannot be compared with each other, only the lines.
- **Numbers count as errors** when the model writes "19" and the reference "nineteen". A person reading along would not notice.
- **Translation.** chrF compares pieces of up to six characters with one human translation. There are many right translations, so even a very good
  one rarely gets more than 60, and Korean endings lower the value further. It is good for comparing models with each other and for noticing when
  one got worse.
- **Models of the server** are made for graphics cards, where Whisper uses `float16`. On the processor it uses `int8`; the accuracy is about the same, the
  time is not.
- **Intervals.** With 50 recordings for each language, a difference is only real when the intervals barely touch.

## How it is measured

| | |
|---|---|
| Material | [FLEURS](https://huggingface.co/datasets/google/fleurs) (Google, CC BY 4.0), test part, fixed version: people read sentences from Wikipedia. The first 50 recordings for each of four languages; for translation, the first 100 sentences that both languages have. |
| Code | For the app's models, a small program that contains the app's own recognizer, translator and sentence logic (`app/bench/DeskCaption.Bench/Program.cs`). For the server's, its own classes. |
| Settings | the ones users get. For speech the spoken language is given, in the live part it is found by the app. No sentence is measured twice, no slow one is left out. |
| Normalization | Unicode NFKC, small letters, no punctuation; for characters also no spaces (`bench/score.py`) |
| Interval | bootstrap over the recordings, 95 % |
| Live | 20 English recordings one after the other at the speed of speech, with a pause between them, translated into Korean. The clock starts when the last word is over, so the pause that ends a sentence is part of the time. |

What this does not show: several people at once, music under the voice, telephone sound, strong accents. FLEURS is read clearly, so expect more errors
in a real meeting.

## Repeat it, or add your PC

You need a copy of the source code that is set up for development, see `CONTRIBUTING.md`.

```powershell
$py = 'server\.venv\Scripts\python.exe'
& $py -m pip install --require-hashes -r bench\requirements.txt
dotnet build -c Release app\bench\DeskCaption.Bench
& $py bench\fetch.py                                        # the recordings, 72 MB
& $py bench\run.py speech-nano translate-small live --name my-pc --device "NVIDIA GeForce RTX 4070"
& $py bench\report.py                                       # writes this page
```

Results of other hardware are welcome, above all of graphics cards. Send `bench\results\my-pc.json` in a pull request. The file holds the names of the
processor and the graphics card, the size of the memory and the version of Windows, and nothing else about the PC.

## When a model changes

A new model, a new llama.cpp or a change of the sentence rules is measured on the same PC before and after:

```powershell
& $py bench\report.py --against before.json after.json
```

It fails when any language got worse by more than 3 points, or when live captions or translations come half as late again and at least 0.3 s later.
This is a step for people: it needs the models and a quiet PC, so GitHub does not run it. The numbers belong into the pull request.
