# 관리형 UDP 조사: Pinggy는 제품 기본안에서 제외

확인일: 2026-12-01. 사용자는 무료 연결의 60분 강제 종료를 거부했다. **Pinggy Free는 현재 제품 요구를 충족하지 않으며 앱에 연결하거나 배포하지 않는다.** 구현 후보 코드는 `experiments/pinggy-probe`로 격리했다. 제품 화면·기본 연결·빌드 스크립트에는 채택하지 않았다.

## Playit 최초 guest 발급의 실제 결과

공개 클라이언트 소스에 선언된 `POST https://api.playit.gg/login/create/guest`에 빈 JSON으로 단 한 번 요청했다. 새 HttpClient를 사용해 기존 쿠키·에이전트 키·개인 계정 없이 시험했다. 결과는 **HTTP 400 / `status=fail` / `data=NoLongerSupported`**였다. 재시도·헤더 변경·CAPTCHA·기능 차단 우회는 하지 않았다. 계정·자격 정보·터널은 생성되지 않았다.

[보존한 결과](evidence/playit-anonymous-bootstrap.json). 이 결과는 해당 신규 guest API 경로의 지원 종료를 입증하며, Playit의 모든 계약·self-managed 통합 가능성까지 부정하는 증거는 아니다.

## Pinggy에서 실제 확인한 것

공식 Node SDK `@pinggy/pinggy@0.5.4`와 공식 Windows x64 native 빌드로 **한 개의 익명 임시 UDP 세션**을 시험했다. 사용자 계정·토큰·브라우저·디바이스 가입·자동 재접속은 사용하지 않았다. 설치 스크립트는 실행하지 않았다.

- `createTunnel({forwarding:"udp://127.0.0.1:<local-port>",serverAddress:"free.pinggy.io:443",autoReconnect:false})`, `start()`, `urls()`로 공개 UDP 주소를 받았다. 주소는 메모리에서만 사용하고 Git·로그에서는 가렸다.
- 일반 UDP 소켓 두 개가 각각 64·1024·1200바이트를 보내고 동일한 바이트를 돌려받았다. 로컬 에코 서버는 두 개의 서로 다른 송신 peer를 관측했다. 참가자 쪽에는 SDK가 없었다.
- `stop()`가 완료됐고 SDK 상태가 `closed`가 됐으며 시험 프로세스가 끝나고 로컬 UDP 포트가 해제됐다.
- **전체 시험의 `passed`는 false다.** 중지 후 `isActive()`를 호출하는 검사 코드에서 예외가 났고, 이후 `closeAllTunnels()` 정리도 예외를 반환했다. SDK 소스에서 `stop()`는 active object를 비우지만 이 두 API는 그 active object를 요구하는 경로를 확인했다. 따라서 위의 여섯 바이트 왕복 성공과 전체 검사 실패를 구분한다. 중지 후 외부 패킷이 더 이상 전달되지 않는지는 이 시험에서 실행되지 않았다.

[원래 시험 결과](evidence/pinggy-node-udp.json). 같은 컴퓨터의 두 소켓이 실제 공개 중계를 왕복한 시험이며 서로 다른 두 인터넷 회선·원본 게임·장시간 플레이의 증거는 아니다.

## 시간 제한과 주소 수명

[공식 홈페이지](https://pinggy.io/)의 Pricing → Free는 `60 minutes tunnel timeout`을 명시한다. 같은 페이지의 주소 변경 FAQ도 무료 터널을 닫거나 제한 시간에 도달한 뒤 새 터널을 시작하면 새 URL이 배정된다고 설명한다. [장기 연결 문서](https://pinggy.io/docs/guides/long_running_tunnels/)는 Pro 토큰을 사용하는 별도 경로다.

이 제한을 자동 재연결로 숨기거나 무료 장기 고정 방이라고 표현하지 않는다. 유료 구매·체험 가입은 하지 않았다. 시간 제한 거부 이후 추가 C# 공개 터널 시험도 시작하지 않았다.

## Native .NET 경로의 근거와 검증 한계

공식 [libpinggy v0.3.2 배포](https://github.com/Pinggy-io/libpinggy/releases/tag/v0.3.2)의 Windows x64 MT ZIP을 받고 GitHub 배포 digest와 대조했다. 그 DLL은 앞의 Node 시험이 사용한 DLL과 바이트가 같다.

| 항목 | 실제 식별자 |
| --- | --- |
| 원본 ZIP SHA256 | `f704de3b8181db841f6aceb0b2ee41ae550352d7c10f683a9d3d191d80e912fa` |
| `pinggy.dll` SHA256 | `62910e8b2b94d969cbe19eb1cc29f32742834b4f72e6c5fa5eee7506de5e8bd2` |
| 라이브러리 보고 버전 | `0.3.2` |
| 라이브러리 보고 commit | `6b8804bc2162929c223eb266b18e400c8687f5f8` |

C# Cdecl 호출로 버전·commit을 읽었고 바인딩이 요구하는 export들의 존재를 확인했다. 이 검사는 configuration·tunnel·network 함수를 호출하지 않았다. [C# metadata/export 결과](evidence/pinggy-native-metadata.json)

[공식 C header](https://github.com/Pinggy-io/libpinggy/blob/v0.3.2/src/sdk/pinggy.h)의 reference는 `uint32`, boolean은 `uint8`, URL callback의 배열 길이는 `int16`, 문자열은 UTF-8 `char*`다. 주소는 established callback의 `char**`에서 즉시 복사한다. `start_non_blocking` 후 전용 worker에서 `resume_timeout`을 호출하며 종료는 stop → poll 종료 확인 → tunnel/config reference 해제 순서로 구성했다. 콜백 delegate와 DLL 수명도 worker에 둔다.

격리한 C# 프로젝트는 빌드 가능하지만, 그 연결·취소·종료 코드는 **실제 공개 세션으로 검증하지 않았다.** Node SDK의 데이터 왕복이나 metadata 검사로 이 구현의 정상 동작을 확정하지 않는다.

## 코드 라이선스와 서비스 조건

실제 DLL에 대응하는 [v0.3.2 source LICENSE](https://github.com/Pinggy-io/libpinggy/blob/v0.3.2/LICENSE)와 C header는 Apache-2.0이다. Node wrapper의 별도 MIT 고지와 구분한다. 배포 ZIP에는 DLL·LIB·header만 있어 라이선스 고지를 따로 보존해야 한다. 고정 source의 nlohmann/json MIT도 확인했다. 빌드는 OpenSSL 3를 링크하지만 실제 DLL의 정적 의존성 공지를 전부 검수한 상태는 아니므로 바이너리를 앱 배포물에 복사하지 않았다.

[Pinggy 서비스 약관](https://pinggy.io/terms_of_service/)은 소스 라이선스와 별도로 서비스·고객 계정·클라이언트 배포 권한을 규정한다. 개발자 계정으로 제공하는 경우와 고객 각자의 계정으로 배포하는 경우를 구분하며 후자는 사전 서면동의 경계가 있다. 이 독립 앱의 무계정 통합 형태에 대한 제공자 개별 승인은 확보하지 않았다. 코드의 Apache 허용 범위를 관리형 서비스의 무조건적 통합 허가로 확대하지 않는다.

원문·아카이브·헤더·해시는 RES의 `research/pokemon-party-companion/sources/pinggy-2026-12-01`에 보존했고 실행 근거는 `evidence/{relay-bootstrap-2026-12-01,pinggy-udp-2026-12-01}`에 있다. 계정 연락·구매·공개 배포는 수행하지 않았다.
