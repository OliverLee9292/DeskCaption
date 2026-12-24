# Configuration of the server

[한국어](../ko/configuration.md)

The settings are in `server\config.json`. Setup writes it; you can edit it with Notepad. Restart the server after a change:
`Restart-Service DeskCaption` as administrator. The server checks the file when it starts and names the setting that is wrong.

A setting that is not in the file has its default. Relative paths in `server\config.json` start at the repository folder. Unknown
settings are ignored and kept.

To use another settings file, set the environment variable `DESKCAPTION_CONFIG` or use `deskcaption-server --config FILE ...`.
Everything then belongs to the folder of that file: certificate, invites, logs, the published app, and also relative paths. So
setup looks for `models\` and `runtime\` there, and downloads them again if they are missing. To share the files of another
installation, write full paths into `whisper_model`, `llm_model` and `llama_server`.

## Reference

| Setting | Default | Meaning |
|---|---|---|
| `host_ip` | | Address the apps connect to: an IP address or a name. It is in the certificate and in every invite. Change it with `setup --host`. |
| `port` | `18443` | Port for the apps. It is in every invite. |
| `bind` | `0.0.0.0` | Address the server listens on. The default is every network card of the PC. |
| `server_name` | | Name the app shows for this server, for example `Research team`. Part of new invites. |
| `max_sessions` | `8` | PCs at the same time. The next one is told that the server is full. |
| `token` | | One token that several apps may use, in readable form. Leave it out: an invite does the same and can be revoked. |
| `target_language_code` | asked by setup | Language to translate into. An app can choose another one. Speech in this language is not translated. |
| `target_language`, `translation_style` | from the list | English name of the language and an extra instruction for the translator. Needed only for a language that is not in the list, or for another style. |
| `whisper_model` | `models/whisper-large-v3-turbo` | Speech model: a folder with a CTranslate2 model, or a model name that faster-whisper downloads. |
| `speech_device` | `cuda` | `cuda` (NVIDIA card) or `cpu` |
| `speech_compute` | | Number format of the speech model. Empty: `float16` on the card, `int8` on the processor. |
| `llm_model` | `models/gemma-4-E4B-it-Q4_K_M.gguf` | Translation model (GGUF file). |
| `llama_server` | `runtime/llama/llama-server.exe` | The llama.cpp program. Setup sets it to the build it installed. |
| `llama_dll_dir` | | Folder with the CUDA files if they are not next to the program. |
| `llm_device` | | Empty: llama.cpp decides. `none`: processor. `CUDA0`: the first card. |
| `llm_port` | `0` | Port on this PC for the translation program. `0`: a free one at every start. |
| `llm_parallel` | `6` | Translations at the same time. |
| `pause_sec` | `0.6` | Pause that ends a sentence, see [below](#where-a-sentence-ends). |
| `max_utt_sec` | `12` | Longest sentence, 2 to 28 seconds. |
| `interim_sec` | `1` | How often the sentence in progress is recognized for the live line. `0`: no live lines. |
| `merge_window_sec` | `4` | A sentence without a full stop is translated again together with the next one if that ends within this time. |
| `idle_unload_sec` | `600` | After this long without work, the models leave the graphics card. `0`: they stay. Coming back takes seconds, from a hard disk up to a minute. |
| `log_dir` | `logs` next to the file | Folder for the logs. |
| `suggested` | | A note that setup keeps for itself: what suited the hardware the last time. |

## Languages

Speech can be in any language that Whisper knows, about 100. The server finds out the language of every sentence of 2 seconds or more,
so it follows a speaker who changes the language. English, Korean and Chinese were tested.

Translation goes into one of these: `ko` `en` `ja` `zh` `es` `fr` `de` `it` `pt` `ru` `vi` `th` `id` `hi` `ar` `tr` `pl` `nl` `uk`.
Change it with `deskcaption-server setup --language ja`. For another language, write its code and English name into the
settings: `"target_language_code": "fi", "target_language": "Finnish"`.

The quality depends on the pair of languages. The models were chosen by measuring English to Korean. Look at a few minutes of your own
material when you use another pair.

## Models

Setup chooses by hardware:

| Hardware | Speech | Translation | llama.cpp |
|---|---|---|---|
| 8 GB card or larger | Whisper large-v3-turbo | Gemma 4 E4B | CUDA 13.5 |
| 4 to 6 GB card | Whisper large-v3-turbo | Hy-MT3 1.8B | CUDA 13.5 |
| Driver older than 580, or GTX 10 cards | the same | the same | CUDA 12.4, or Vulkan |
| No suitable card | Whisper small | Hy-MT3 1.8B | on the processor |

After a new graphics driver or card, run `deskcaption-server setup` again. If something better suits the PC now, setup offers it.
Models and programs that you chose yourself stay.

Hy-MT3 is a small model made only for translation. It gets no instruction about style and no earlier sentences, so names and tone
can change from sentence to sentence.

Any chat model in GGUF format that llama.cpp runs can take Gemma's place: set `llm_model`. The instruction to it is plain
text. A file name that starts with `Hy-MT` gets the wording that model was trained on. Keep an eye on the licenses.

## Where a sentence ends

Shorter pauses give faster captions, but more sentences are cut in two. The limit therefore falls while a sentence grows:

| Length so far | Pause that ends it |
|---|---|
| up to 6 s | 0.6 s (`pause_sec`) |
| up to 10 s | 0.35 s |
| longer | 0.2 s |

All three change in proportion when you change `pause_sec`. A sentence that reaches `max_utt_sec` is cut at its weakest
point in the last 70 percent, and the rest opens the next sentence. The app for one PC uses the same rules.

| Goal | Change |
|---|---|
| Captions sooner | `pause_sec` 0.4 to 0.5 |
| Fewer cut sentences | `pause_sec` 0.8 to 1.0 |
| More PCs | a faster card, `max_sessions`, and `llm_parallel` up to the number of PCs that translate at once. Speech recognition is the limit when `asr_queue` in [/health](operations.md#health-check) never goes back to 0 or 1 while people use it, or `deskcaption_text_delay_seconds` in [/metrics](operations.md#metrics) rises. |
| Less graphics memory | `llm_parallel` 3 or 4, `"speech_compute": "int8_float16"`, or Hy-MT3 |

## Other programs on the same card

The default models need about 6 GB of graphics memory while captions run, and about 0.5 GB after the idle time. The translation model is
loaded only while someone has translation on. When all programs together need more memory than the card has, Windows moves some to normal
memory and everything becomes very slow: captions took over 40 s instead of 0.7 s in one measurement.

Limit the other program. LM Studio: set *GPU offload* to a part of the model and turn off automatic fitting. Ollama:
set `num_gpu` for the model. Then measure with both running.
