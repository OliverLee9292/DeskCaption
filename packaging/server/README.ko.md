# 자막 번역 서버

팀이 함께 쓰는 실시간 자막·번역 서버입니다. 계산은 이 PC가 하고, 다른 PC에서는 작은 자막 번역 앱만 실행합니다.

비상업 용도로는 무료입니다. 회사에서 쓰려면 [상업용 라이선스](COMMERCIAL.ko.md)가 필요합니다.

## 준비할 것

- 늘 켜 두는 PC. 64비트 Windows 10, 11 또는 Windows Server 2019 이상, 사내망에서 바뀌지 않는 주소
- 팀에서 쓰려면 8GB 이상의 NVIDIA 그래픽카드. 없으면 프로세서로 실행하며 PC 한두 대에 알맞습니다
- Python 3.11, 3.12, 3.13 중 하나. 없으면 `install.cmd`가 물어보고 설치합니다
- 메모리 16GB, 디스크 공간 20GB. 처음 설치할 때는 인터넷 연결이 필요합니다

## 설치

1. ZIP 파일의 압축을 모두 풀고 이 폴더를 계속 둘 곳으로 옮깁니다. 예: `D:\DeskCaption`
2. `install.cmd`를 더블클릭합니다. 서버를 설치하고, 이 PC에 맞는 모델을 내려받아 시험합니다.
   묻는 말에는 대괄호 안의 답이 맞으면 Enter만 누릅니다. 이 PC의 주소는 모든 초대에 들어가므로, 네트워크 담당자에게 주소를 고정해 달라고 하십시오.
3. Windows와 함께 시작할지 물으면 Enter를 누릅니다. 이제 PC를 켜면 서버가 시작되고 방화벽에서 포트도 열립니다. 나중에 하려면
   `install-service.cmd`를 더블클릭합니다.

아직 서명하지 않은 파일이라 처음 열 때 *Windows의 PC 보호* 화면이 나올 수 있습니다. **추가 정보 → 실행**을 누릅니다.

## 팀원 연결

`invite.cmd`를 더블클릭하고 쓸 사람의 이름을 적습니다. `clients\` 안에 앱과 초대가 함께 든 폴더가 생깁니다. 폴더를 통째로 복사해 주면, 받은 사람은
폴더의 `DeskCaption.exe`를 열고 **연결**을 누르면 됩니다. 번역도 보려면 자막 창에서 **번역 켜기**를 누릅니다.

나중에 초대를 취소하려면 탐색기에서 이 폴더를 열고 위쪽 주소 표시줄에 `powershell`을 적어 Enter를 누른 뒤, 열린 창에 적습니다.

```
server\.venv\Scripts\deskcaption-server.exe revoke 홍길동
```

## 문제가 있을 때

```
server\.venv\Scripts\deskcaption-server.exe doctor
```

같은 방법으로 실행하면 모든 부분을 점검하고 해결 방법을 알려 줍니다. 자세한 내용: [서버 설치](docs/ko/server.md), [운영](docs/ko/operations.md),
[문제 해결](docs/ko/troubleshooting.md)

## 업데이트

1. 서버를 멈춥니다. 관리자 PowerShell에서: `Stop-Service DeskCaption`
2. 새로 받은 ZIP 파일을 다른 곳에 풀고, 그 안의 `DeskCaption-Server` 폴더에 든 것을 모두 복사해 이 폴더에 덮어씁니다. 설정, 인증서, 초대, 모델은
   그대로 남습니다.
3. `install.cmd`를 더블클릭하고, 마지막에 Windows와 함께 시작할지 물으면 Enter를 누릅니다. 서버가 다시 시작됩니다.

함께 든 새 앱은 팀원들에게 업데이트로 제공됩니다.
