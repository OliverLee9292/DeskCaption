# 자막 번역 서버

팀이 함께 쓰는 실시간 자막·번역 서버입니다. 계산은 이 PC가 하고, 다른 PC에서는 작은 자막 번역 앱만 실행합니다.

비상업 용도로는 무료입니다. 회사에서 쓰려면 [상업용 라이선스](COMMERCIAL.ko.md)가 필요합니다.

## 준비할 것

- 늘 켜 두는 PC. 64비트 Windows 10, 11 또는 Windows Server 2019 이상, 사내망에서 바뀌지 않는 주소
- 팀에서 쓰려면 8GB 이상의 NVIDIA 그래픽카드. 없으면 프로세서로 실행하며 PC 한두 대에 알맞습니다
- Python 3.11, 3.12, 3.13 중 하나: `winget install Python.Python.3.13`
- 메모리 16GB, 디스크 공간 20GB. 처음 설치할 때는 인터넷 연결이 필요합니다

## 설치

1. 이 폴더를 계속 둘 곳으로 옮깁니다. 예: `D:\DeskCaption`
2. `install.cmd`를 더블클릭합니다. 서버를 설치하고, 이 PC에 맞는 모델을 내려받아 시험한 뒤 **초대 코드**를 보여 줍니다.
3. `install-service.cmd`를 더블클릭합니다. 이제 Windows와 함께 서버가 시작되고 방화벽에서 포트가 열립니다.

## 팀원 연결

팀원마다 초대를 하나씩 줍니다. 아래 명령은 앱과 초대가 함께 든 폴더를 만듭니다. 폴더째 전달하면 됩니다.

```
server\.venv\Scripts\deskcaption-server.exe make-client C:\자막번역-홍길동
```

받은 사람이 폴더의 `DeskCaption.exe`를 실행하면 바로 자막이 나옵니다. 나중에 취소하는 명령: `deskcaption-server.exe revoke 자막번역-홍길동`

## 문제가 있을 때

```
server\.venv\Scripts\deskcaption-server.exe doctor
```

모든 부분을 점검하고 해결 방법을 알려 줍니다. 자세한 내용: [서버 설치](docs/ko/server.md), [운영](docs/ko/operations.md),
[문제 해결](docs/ko/troubleshooting.md)

## 업데이트

1. 서버를 멈춥니다. 관리자 PowerShell에서: `Stop-Service DeskCaption`
2. 새로 받은 파일을 이 폴더에 덮어씁니다. 설정, 인증서, 초대, 모델은 그대로 남습니다.
3. `install.cmd`를 더블클릭하고, 끝나면 `install-service.cmd`를 더블클릭합니다. 서버가 다시 시작됩니다.

함께 든 새 앱은 팀원들에게 업데이트로 제공됩니다.
