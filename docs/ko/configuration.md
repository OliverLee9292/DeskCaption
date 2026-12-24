# 서버 설정

[English](../en/configuration.md)

설정은 `server\config.json`에 있습니다. 설치할 때 만들어지고 메모장으로 고칠 수 있습니다. 고친 뒤에는 관리자 PowerShell에서
`Restart-Service DeskCaption`으로 서버를 다시 시작하세요. 서버는 시작할 때 파일을 검사하고 잘못된 설정의 이름을 알려 줍니다.

파일에 없는 설정은 기본값을 씁니다. `server\config.json` 안의 상대 경로는 서버 폴더에서 시작합니다. 모르는 설정은 무시하고 그대로 둡니다.

다른 설정 파일을 쓰려면 환경 변수 `DESKCAPTION_CONFIG`에 적거나 `deskcaption-server --config 파일 ...`로 실행합니다. 이때는 인증서, 초대, 로그,
올려 둔 앱, 상대 경로가 모두 그 파일이 있는 폴더를 기준으로 합니다. 그래서 `models\`와 `runtime\`도 거기서 찾고, 없으면 다시 내려받습니다. 다른 곳에
설치한 파일을 같이 쓰려면 `whisper_model`, `llm_model`, `llama_server`에 전체 경로를 적으세요.

## 설정 항목

| 설정 | 기본값 | 뜻 |
|---|---|---|
| `host_ip` | | 앱이 접속하는 주소(IP 주소나 이름). 인증서와 모든 초대에 들어갑니다. `setup --host`로 바꿉니다. |
| `port` | `18443` | 앱이 접속하는 포트. 모든 초대에 들어갑니다. |
| `bind` | `0.0.0.0` | 서버가 연결을 받는 주소. 기본값은 이 PC의 모든 네트워크 카드입니다. |
| `server_name` | | 앱에 보이는 서버 이름. 예: `리서치팀`. 새로 만드는 초대부터 들어갑니다. |
| `max_sessions` | `8` | 동시에 쓸 수 있는 PC 수. 더 접속하면 자리가 없다고 알려 줍니다. |
| `token` | | 여러 앱이 같이 쓰는 토큰. 읽을 수 있는 글자로 저장됩니다. 비워 두세요. 초대가 같은 일을 하고 하나씩 취소할 수도 있습니다. |
| `target_language_code` | 설치할 때 물음 | 번역할 언어. 앱마다 다른 언어를 고를 수 있습니다. 이 언어로 한 말은 번역하지 않습니다. |
| `target_language`, `translation_style` | 목록의 값 | 언어의 영어 이름과 번역기에 주는 추가 지시. 목록에 없는 언어나 다른 문체가 필요할 때만 씁니다. |
| `whisper_model` | `models/whisper-large-v3-turbo` | 받아쓰기 모델. CTranslate2 모델 폴더나 faster-whisper가 내려받을 모델 이름입니다. |
| `speech_device` | `cuda` | `cuda`(NVIDIA 카드) 또는 `cpu` |
| `speech_compute` | | 받아쓰기 모델의 숫자 형식. 비워 두면 카드에서는 `float16`, 프로세서에서는 `int8`입니다. |
| `llm_model` | `models/gemma-4-E4B-it-Q4_K_M.gguf` | 번역 모델(GGUF 파일) |
| `llama_server` | `runtime/llama/llama-server.exe` | llama.cpp 프로그램. 설치할 때 설치한 빌드로 정해집니다. |
| `llama_dll_dir` | | CUDA 파일이 프로그램과 다른 곳에 있을 때 그 폴더 |
| `llm_device` | | 비워 두면 llama.cpp가 정합니다. `none`은 프로세서, `CUDA0`은 첫 번째 카드입니다. |
| `llm_port` | `0` | 번역 프로그램이 이 PC 안에서 쓰는 포트. `0`이면 시작할 때마다 빈 포트를 씁니다. |
| `llm_parallel` | `6` | 동시에 하는 번역 수 |
| `pause_sec` | `0.6` | 문장을 끝내는 쉼의 길이. [아래](#문장이-끝나는-곳) 참고 |
| `max_utt_sec` | `12` | 가장 긴 문장. 2~28초 |
| `interim_sec` | `1` | 말하는 도중에 글자를 보여 주려고 다시 받아쓰는 간격. `0`이면 보여 주지 않습니다. |
| `merge_window_sec` | `4` | 마침표 없이 끝난 문장은 다음 문장이 이 시간 안에 끝나면 함께 다시 번역합니다. |
| `idle_unload_sec` | `600` | 일이 없는 채로 이 시간이 지나면 모델을 그래픽카드에서 내립니다. `0`이면 내리지 않습니다. 다시 올릴 때 몇 초, 하드디스크에서는 1분까지 걸립니다. |
| `log_dir` | 설정 파일 옆의 `logs` | 로그 폴더 |
| `suggested` | | 설치 프로그램이 지난번에 하드웨어에 맞춰 고른 것을 적어 두는 자리 |

## 언어

받아쓰기는 Whisper가 아는 약 100개 언어로 됩니다. 2초가 넘는 문장마다 언어를 알아내므로 말하는 사람이 언어를 바꿔도 따라갑니다. 영어, 한국어,
중국어로 시험했습니다.

번역할 수 있는 언어: `ko` `en` `ja` `zh` `es` `fr` `de` `it` `pt` `ru` `vi` `th` `id` `hi` `ar` `tr` `pl` `nl` `uk`. 바꾸는 명령은
`deskcaption-server setup --language ja`입니다. 목록에 없는 언어는 코드와 영어 이름을 설정에 적습니다:
`"target_language_code": "fi", "target_language": "Finnish"`

번역 품질은 언어 조합에 따라 다릅니다. 모델은 영어를 한국어로 옮긴 결과를 재서 골랐습니다. 다른 조합을 쓴다면 실제로 볼 자료를 몇 분 틀어 보고
판단하세요.

## 모델

설치할 때 하드웨어에 맞춰 고릅니다.

| 하드웨어 | 받아쓰기 | 번역 | llama.cpp |
|---|---|---|---|
| 8GB 이상인 카드 | Whisper large-v3-turbo | Gemma 4 E4B | CUDA 13.5 |
| 4~6GB인 카드 | Whisper large-v3-turbo | Hy-MT3 1.8B | CUDA 13.5 |
| 드라이버가 580보다 오래됐거나 GTX 10 카드 | 같음 | 같음 | CUDA 12.4 또는 Vulkan |
| 맞는 카드 없음 | Whisper small | Hy-MT3 1.8B | 프로세서에서 실행 |

그래픽 드라이버나 카드를 바꾼 뒤에는 `deskcaption-server setup`을 다시 실행하세요. 더 알맞은 것이 있으면 권해 줍니다. 직접 고른 모델과 프로그램은
바꾸지 않습니다.

Hy-MT3는 번역만 하는 작은 모델입니다. 문체에 관한 지시나 앞 문장을 받지 않으므로 이름이나 말투가 문장마다 달라질 수 있습니다.

Gemma 대신 llama.cpp로 돌릴 수 있는 GGUF 대화 모델을 `llm_model`에 적어도 됩니다. 지시는 보통 글로 줍니다. 파일 이름이 `Hy-MT`로 시작하면 그 모델이
학습한 문구를 씁니다. 모델의 라이선스를 꼭 확인하세요.

## 문장이 끝나는 곳

짧은 쉼에서 끊으면 자막이 빨라지지만 문장이 둘로 잘리는 일이 많아집니다. 그래서 문장이 길어질수록 기준을 줄입니다.

| 지금까지의 길이 | 문장을 끝내는 쉼 |
|---|---|
| 6초까지 | 0.6초(`pause_sec`) |
| 10초까지 | 0.35초 |
| 그 이상 | 0.2초 |

`pause_sec`을 바꾸면 세 값이 같은 비율로 바뀝니다. `max_utt_sec`까지 이어진 문장은 뒤쪽 70% 가운데 말소리가 가장 약한 곳에서 자르고 나머지는 다음
문장의 시작으로 넘깁니다. 개인용 앱도 같은 규칙을 씁니다.

| 바라는 것 | 바꿀 것 |
|---|---|
| 자막을 더 빨리 | `pause_sec` 0.4~0.5 |
| 문장이 덜 잘리게 | `pause_sec` 0.8~1.0 |
| 더 많은 PC | 더 빠른 카드, `max_sessions`, 그리고 동시에 번역하는 PC 수까지 `llm_parallel`. 쓰는 동안 [/health](operations.md#상태-확인)의 `asr_queue`가 0이나 1로 돌아오지 않거나 [/metrics](operations.md#지표)의 `deskcaption_text_delay_seconds`가 늘어나면 받아쓰기가 한계에 닿은 것입니다. |
| 그래픽 메모리를 덜 쓰게 | `llm_parallel` 3이나 4, `"speech_compute": "int8_float16"`, 또는 Hy-MT3 |

## 같은 카드를 쓰는 다른 프로그램

기본 모델은 자막이 나오는 동안 그래픽 메모리를 약 6GB, 쉬는 시간이 지난 뒤에는 약 0.5GB 씁니다. 번역 모델은 누군가 번역을 켜 둔 동안에만 올립니다.
모든 프로그램이 쓰는 메모리가 카드 용량을 넘으면 Windows가 일부를 일반 메모리로 옮기고 전체가 매우 느려집니다. 한 번 재 보니 0.7초 걸리던 자막이
40초를 넘었습니다.

다른 프로그램의 사용량을 줄이세요. LM Studio는 *GPU offload*를 모델의 일부로 정하고 자동 맞춤을 끕니다. Ollama는 모델의 `num_gpu`를 정합니다. 그런
다음 둘을 같이 켜고 다시 재 보세요.
