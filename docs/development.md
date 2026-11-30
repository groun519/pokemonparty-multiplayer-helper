# 개발 안내

Windows와 .NET SDK 10.0.404 또는 같은 feature band의 후속 패치를 사용한다. 배포 런타임은 .NET 10.0.15로 고정하며 갱신할 때 실제 런타임의 고지도 함께 확인한다.

## 빌드와 검사

```powershell
.\build.ps1 -Task Build
.\build.ps1 -Task Check
.\build.ps1 -Task Publish
```

`Build`는 앱을 빌드한다. `Check`는 앱·검사 도구를 빌드한 뒤 기본 검사와 밝은/어두운 테마의 네이티브 UI 렌더링을 실행한다. `Publish`는 같은 검사를 통과한 뒤 Windows x64용 실행 환경 포함 EXE와 ZIP을 만든다. 기본 검사에서는 원본 게임과 외부 중계에 접속하지 않는다.

기본 배포 폴더의 앱이 실행 중이면 `-OutputDirectory 'artifacts/release-v0.1.0'`처럼 별도 배포 폴더를 지정한다. ZIP 이름의 버전은 `Directory.Build.props`에서 읽는다. [버전과 릴리스 정책](releasing.md).

다른 위치의 SDK는 `-DotnetPath 'C:\path\dotnet.exe'`로 지정한다. 스크립트가 바꾸는 SDK 관련 환경 변수는 해당 프로세스에만 적용하며 반환 시 복원한다.

원본 서버 검사는 다음과 같이 명시적으로 실행한다.

```powershell
.\build.ps1 -Task Check -GameFolder 'C:\Games\Pokemon Party!_20261125'
```

이 검사는 원본 서버의 UDP 수신·종료와 핵심 원본 파일 해시를 확인한다. 현재 실행 중인 서버가 있으면 먼저 종료하거나 별도 시험 환경을 사용한다.

기본 검사 결과는 `artifacts/checks`, UI 이미지와 상태별 검사 결과는 `artifacts/ui/{light,dark}`에 생성된다. 검사 결과의 의미와 실제 게임 검증 범위는 [검증 기록](verification.md)을 따른다.

## 실제 공개 중계 검사

Release 검사 도구를 빌드한 뒤 .NET 10 런타임이 있는 환경에서 실행한다.

```powershell
dotnet checks/PartyHelper.Checks/bin/Release/net10.0-windows/PartyHelper.Checks.dll --portal-check
dotnet checks/PartyHelper.Checks/bin/Release/net10.0-windows/PartyHelper.Checks.dll --portal-server-check 'C:\Games\Pokemon Party!_20261125'
```

첫 명령은 공개 중계를 통한 UDP echo를 확인한다. 둘째는 원본 서버·게임을 실행하고 합성 프로토콜 참가자 두 명의 등록과 같은 방 응답, 종료 소유권과 원본 해시를 확인한다. 종료 시 시험이 새로 만든 게임만 정리한다. 합성 클라이언트 응답은 실제 게임 클라이언트 참가·플레이의 검증과 구분한다.

## 구성

| 구성 | 책임 |
| --- | --- |
| `PartyHelper.App` | 창·테마·폴더 선택·접속 코드·로그·도움말과 세션 제어 |
| `GameInstallation` | 원본 게임·서버의 필수 파일과 운영 설정 확인 |
| `GameRuntime` / `GameLaunchView` | 서버·UDP 확인, 긴 경로 호환 실행, 기존 게임 재사용과 수명 추적 |
| `OwnedProcess` | 서버의 종료 소유권과 게임 실행기 자식 추적 |
| `HostingSession` | 시작·취소·실패 정리·종료 감시와 중계 복구 |
| `PortalClientStore` | 고정 공식 실행기 자동 취득·해시 검증·캐시와 MIT 고지 보존 |
| `PortalRelayProvider` | 공개 UDP 준비 확인·노드 전환·연결 감시와 소유 실행기 종료 |
| `UpnpRelayProvider` | 별도 직접 연결 구현. 현재 앱의 기본 경로는 Portal |

중계 경계는 `IRelayProvider`와 `IRelayConnection`이다. HTTP 준비와 UDP 준비를 구분한다. Portal의 HTTP stream 목적지는 앱 소유 TCP 거절 listener로 격리한다.

게임 종료 시 앱 소유 서버와 중계를 정리한다. 호스팅 종료와 도우미 닫기는 게임을 강제 종료하지 않는다. 긴 경로 시작 오류는 원본 바이트를 유지하는 짧은 실행 경로로 처리한다. [시작 오류 근거](game-startup.md).

설정은 `%LOCALAPPDATA%/PokemonPartyHelper/settings.json`, Portal 실행기와 설치별 identity는 같은 디렉터리의 `portal` 아래에 저장한다. identity는 비밀 파일이며 Git·배포물에 포함하지 않는다. 사용자 로그는 최대 500개 항목을 보관하고 원본 실행기의 출력·키를 노출하지 않는다.

## 현재 제품 범위

사용자는 `도우미에서 게임 실행 → 게임 안에서 방 생성 → 접속 코드 공유` 흐름을 채택했다. 게임 내부 방 생성 자동화는 현재 범위에서 제외한다. [자동화 조사](game-auto-host.md)는 판단 근거로 보존한다.

기본 연결의 [Portal 근거](portal-relay.md)와 [다른 후보 조사](relay-alternatives.md)는 별도 문서에 있다. `experiments/pinggy-probe`는 채택하지 않은 실험이며 앱·솔루션·배포물에서 참조하지 않는다.
