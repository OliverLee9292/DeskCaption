# 서버 운영

[English](../en/operations.md)

`deskcaption-server`는 `server\.venv\Scripts\deskcaption-server.exe`를 줄여 쓴 것입니다.

## 모두 정상인지 점검

```powershell
deskcaption-server doctor
```

```
ok    설정 D:\DeskCaption\server\config.json: 포트 18443, 번역할 언어 한국어
ok    192.168.0.10 인증서, 만료까지 9년
ok    서버가 18443번 포트에서 실행 중입니다
ok    Windows 방화벽에 'DeskCaption 18443' 규칙이 있습니다
ok    초대 12개
ok    음성 인식 모델: models/whisper-large-v3-turbo
FAIL  llama.cpp: ggml-cuda.dll 파일이 없습니다. 백신 프로그램이 지웠을 수 있습니다
      -> deskcaption-server setup
```

설치된 파일이 정해진 해시와 같은지 비교하고(1분쯤 걸립니다), 서버가 꺼져 있으면 두 모델을 한 번씩 돌려 봅니다. `--no-models`를 붙이면 모델은
돌리지 않습니다. 문제가 있으면 코드 1로 끝납니다.

## 초대

| 할 일 | 명령 |
|---|---|
| 새 초대 코드 | `deskcaption-server invite --name "김민수"` |
| 앱과 초대가 든 폴더 | `invite.cmd`를 더블클릭하거나 `invite.cmd 김민수 이영희`. 다른 곳에 만들려면 `deskcaption-server make-client E:\공유\리서치팀` |
| 누가 받았고 마지막으로 언제 썼는지 | `deskcaption-server invites` |
| 취소 | `deskcaption-server revoke "김민수"` |

서버를 다시 시작할 필요는 없습니다. 초대를 취소하면 그 초대로 연 연결이 몇 초 안에 끊기고, 앱은 새 코드를 달라고 합니다. 서버에는 토큰의 해시만
있어서 코드를 다시 보여 줄 수 없습니다. 잃어버렸으면 새로 만드세요.

`config.json`에 공용 `token`이 있으면 목록에 공용 토큰으로 나옵니다. 없애려면 파일에서 지우고 서버를 다시 시작합니다.

## 서비스

`Get-Service DeskCaption`으로 실행 중인지 볼 수 있습니다. 관리자 PowerShell에서는 `Restart-Service DeskCaption`, `Stop-Service DeskCaption`,
`Start-Service DeskCaption`을 쓸 수 있습니다.

번역 프로그램(`llama-server.exe`)은 서비스에 딸려 있어서 서비스가 비정상으로 끝나도 같이 끝납니다. 번역 프로그램만 멈추거나 30초(프로세서에서는
60초) 동안 답이 없으면 서버가 다시 시작합니다. 실패할 때마다 더 오래 기다리고, 그동안 자막은 번역 없이 계속 나옵니다. 받아쓰기 모델이 다섯 번 잇달아
실패하거나 한 번의 호출에 60초(프로세서에서는 5분) 안에 답하지 않으면 서버가 스스로 끝나고 서비스가 새로 시작합니다.

## 상태 확인

`GET https://<주소>:<포트>/health`는 토큰 없이 볼 수 있고 숫자만 나옵니다.

```json
{"ok": true, "sessions": 3, "asr_queue": 0, "asr_busy_pct": 41.2, "speech_model_on_gpu": true,
 "translation_model_awake": true, "gpu_mem_mib": "6120"}
```

| 항목 | 뜻 |
|---|---|
| `ok` | 받아쓰기 모델이 올라와 있고 동작함. `false`면 서버가 곧 스스로 끝납니다. |
| `sessions` | 연결된 PC 수 |
| `asr_queue` | 받아쓰기를 기다리는 문장 수. 보통 0에 가깝습니다. |
| `asr_busy_pct` | 서버를 켠 뒤로 받아쓰기에 쓴 시간의 비율 |
| `speech_model_on_gpu`, `translation_model_awake` | 일이 없는 채로 `idle_unload_sec`이 지나면 둘 다 카드에서 내려갑니다. 프로세서로 돌릴 때는 번역 모델이 계속 올라와 있습니다. |
| `gpu_mem_mib` | 첫 번째 카드에서 모든 프로그램이 쓰는 메모리 |

인증서는 서버가 스스로 만든 것입니다. 모니터링 도구가 바로 이 인증서만 받아들이게 하세요. SHA-256은 `server\certs\fingerprint.txt`에 있습니다.

## 지표

`GET https://<주소>:<포트>/metrics`는 시간에 따른 숫자를 [Prometheus](https://prometheus.io) 형식으로 줍니다. 모니터링 도구 대부분이 읽을 수 있습니다.
서버 PC에서는 그냥 볼 수 있고, 다른 PC에서는 초대가 필요합니다. 서버를 얼마나 쓰는지 드러나는 숫자이기 때문입니다.
`deskcaption-server invite --name monitoring`으로 초대를 만들고 그 코드를 bearer 토큰으로 주세요.

```yaml
scrape_configs:
  - job_name: deskcaption
    scheme: https
    authorization: { credentials_file: deskcaption.invite }          # 초대 코드가 든 파일
    tls_config: { ca_file: server.crt }                              # server\certs\server.crt의 복사본
    static_configs: [{ targets: ["192.168.0.10:18443"] }]
```

| 이름(모두 앞에 `deskcaption_`) | 뜻과 살펴볼 때 |
|---|---|
| `up` | 받아쓰기 모델이 답하면 1. 0이면 알림 |
| `text_delay_seconds` | 문장이 끝나고 글자가 나올 때까지의 시간 분포. 95번째 백분위수가 계속 3초를 넘으면 알림 |
| `translation_delay_seconds` | 번역이 나올 때까지의 시간 분포 |
| `sentences_total{result=...}` | 끝난 문장 수: `text`, `nothing`(말이 없음), `skipped`(오류나 과부하로 놓침). `skipped`가 늘면 알림 |
| `translations_total{result=...}` | `done`, `failed`, `skipped` |
| `speech_seconds_total`, `speech_busy_seconds_total` | 받아쓴 말소리의 길이와 거기에 모델이 쓴 시간 |
| `connections`, `connections_limit`, `speech_queue` | 지금 얼마나 바쁜지 |
| `refused_total{reason=...}` | 거절한 연결: 틀린 `token`, 자리가 없음(`full`) |
| `translation_model_awake`, `gpu_memory_used_bytes` | 그래픽카드에 올라와 있는 것 |

이름, 주소, 자막은 들어 있지 않습니다.

## 로그

| 파일 | 내용 |
|---|---|
| `server\logs\server.log` | 연결(`client=<PC 이름>@<주소> invite=<이름> app=<버전>`), 취소한 초대, 번역마다 걸린 시간(`asr_ms`, `mt_ms`, `final_to_translation_ms`), 오류. 10MB씩 지난 파일 3개까지 |
| `server\logs\llm.log`, `llm.previous.log` | 번역 프로그램의 경고와 오류. 이번 실행과 지난 실행 |
| `server\logs\service.err.log` | 서비스가 출력한 내용. 서버가 시작되지 않을 때 볼 곳 |

자막이나 번역은 어느 로그에도 없습니다. 로그는 영어로 남습니다. 앱의 로그는 각 PC의 `%LOCALAPPDATA%\DeskCaption\app.log`에 있습니다.

## 일이 밀릴 때

덜 중요한 일부터 줄입니다.

1. 끝난 문장이 늘 말하는 도중의 글자보다 먼저입니다. 도중의 글자에는 많아야 절반의 시간만 씁니다.
2. 끝난 문장이 2초를 기다리면, 모든 문장이 20초 동안 빨리 처리될 때까지 도중의 글자를 멈춥니다.
3. 5초를 기다리면 받아쓰기를 더 빠른 설정으로 바꾸고, 한 PC의 밀린 문장을 묶어서 받아씁니다.
4. 한 PC의 말소리가 60초 넘게 밀리면 가장 오래된 문장을 버립니다. 번역을 기다리는 문장이 8개를 넘으면 가장 오래된 것은 번역 없이 둡니다. 앱에도
   알려 줍니다.
5. 메시지를 읽지 않는 PC는 200개가 쌓이면 연결을 끊습니다. 앱이 스스로 다시 연결합니다.

한도는 PC마다 따로 셉니다. 한 PC에 문제가 있어도 다른 PC는 늦어지지 않습니다.

## PC를 몇 대까지 쓸 수 있나

RTX 5080 한 장으로 번역을 켠 PC 5대를 동시에 처리했습니다. 문장이 확정되고 번역이 나올 때까지 중앙값 0.66초, 받아쓰기는 전체 시간의 45%를
썼습니다. 공개하기 전 버전으로 잰 값이고, 2.0은 아직 그래픽카드에서 재지 못했습니다. `max_sessions`의 처음 값은 8입니다. 다른 측정값은
[벤치마크](../benchmarks.md)(영어)에 있습니다. 내 서버는 소스 코드에 있는 도구로 재 볼 수 있습니다.

```powershell
deskcaption-server invite --name loadtest
server\.venv\Scripts\python.exe scripts\loadtest.py 8 180 speech1.wav speech2.wav --invite <코드>
```

가상 PC 8대가 180초 동안 파일을 재생합니다. 그동안 `/health`의 `asr_queue`를 지켜보세요.

## 바꿀 때 할 일

| 바꿀 것 | 순서 | 앱에서 할 일 |
|---|---|---|
| 언어, 시간, 한도 | `config.json`을 고치거나 옵션을 붙여 setup을 실행하고 다시 시작 | 없음 |
| 모델 | `deskcaption-server setup --translation hy-mt3` 또는 `llm_model`에 파일을 적고 다시 시작 | 없음 |
| 주소나 포트 | `deskcaption-server setup --host 192.168.0.11 --port 18444`, `install-service.cmd`, 새 초대 | 새 초대 필요 |
| 인증서 | `deskcaption-server setup --new-certificate`, 다시 시작, 새 초대 | 새 초대 필요 |

## 백업

`server\config.json`, `server\certs\`, `server\data\`를 백업하세요. 새 서버에 이 파일들을 두면 앱에게는 같은 서버입니다. 나머지는 다시 내려받을 수
있습니다. 이 파일이 있으면 서버를 쓸 수 있으니 백업도 안전한 곳에 두세요.
