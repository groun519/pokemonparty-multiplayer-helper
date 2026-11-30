# 사용 조건과 확인 상태

확인일: 2026-12-01. RES의 조건 기록 C066·C067·C068·C069와 .NET 런타임 확인을 이 프로젝트에 적용한다. 원본과 상세 실험은 RES의 `research/pokemon-party-companion`에 보존했다. 이 문서는 현재 앱에 적용되는 범위와 후속 조치 시점을 관리한다.

| 대상 | 확인한 조건·현재 상태 | 조치 시점 |
| --- | --- | --- |
| 앱 자체 코드 | 사용자가 만든 초기 저장소의 MIT LICENSE, Copyright (c) 2026 groun519를 유지한다. | 복제·수정·배포 시 해당 고지를 보존한다. |
| 포켓몬 파티 원본 | 제작자는 멀티플레이에서 개조·디버그 모드를 피하라고 요청했고 서버 개설 문의는 지원하지 않는다고 설명했다. 앱은 원본을 실행하며 패치·재배포하지 않는다. 독립 도우미의 별도 배포 허용 범위는 제작자의 개별 답변으로 확인하지 않았다. | 게임 통합 사용 방식 변경 및 공개 배포 전 관련 범위를 확인한다. |
| 게임·자산의 AI 입력 | 일반 플레이 허용을 게임 소스·자산의 AI 입력 허가로 확대하지 않는다. 이번 조사는 아카이브 목록·PE 정보·좁은 실행 설정과 실제 프로세스·운영 오류를 확인했으며 게임 소스·자산 원문을 모델 입력으로 제공하지 않았다. | 원문 입력·분석 범위를 바꾸기 전 별도 확인한다. |
| .NET Core/Windows Desktop Runtime 10.0.15 | 실제 배포용 NuGet 런타임 패키지의 MIT LICENSE를 확인했고 Core THIRD-PARTY-NOTICES를 `third-party`에 보존했다. 앱은 해당 런타임을 self-contained 배포물에 포함한다. | 배포 시 고지를 포함한다. 런타임 갱신 시 실제 패키지·고지·지원 범위를 함께 갱신한다. |
| playit 후보 | 에이전트의 BSD-2-Clause와 서비스 약관은 별개다. 약관 3.4는 제3자 제공·묶음 제공 등에서 사전 서면동의를 요구한다. 도우미의 구체적인 적용 여부는 미확인이다. 현재 앱에 playit 바이너리·자동 계정 생성·서비스 인증을 넣지 않았다. | 서비스 통합·배포 형태를 결정하기 전 적용 범위를 확인하고 해당 시 필요한 동의를 확보한다. |
| playit guest 발급 상태 | 공식 공개 클라이언트가 선언한 guest API에 자격 정보 없는 빈 JSON 요청 1회가 HTTP 400 `NoLongerSupported`를 반환했다. 계정·터널은 생성되지 않았다. | 이 경로를 재도입하기 전 제공자가 지원하는 새 최초 발급 계약을 확인한다. |
| Pinggy 실험 | 익명 공개 UDP 왕복은 확인했으나 공식 Free는 60분 후 종료·재시작 시 새 주소를 명시한다. 사용자 목표에 맞지 않아 기본 앱에서 제외했다. C# 코드는 experiments에만 있고 바이너리는 배포하지 않는다. | 재도입 전 시간·요금 정책, 서비스 통합 범위, 실제 DLL의 Apache-2.0 및 정적 의존성 고지를 확인한다. 계정별 클라이언트 배포의 사전 동의 조항을 독립 무계정 도우미에 적용할지는 미확인이다. |
| Portal v2.8.0 기본 연결 | 공식 실행기를 처음에 자동 취득하고 고정 SHA256·크기 검증·캐시를 사용한다. MIT 원문을 캐시 옆과 third-party에 보존했다. 앱 기본 provider로 통합하고 공개 UDP·동일 주소 갱신·정리와 원본 서버의 두 합성 참가자 등록·같은 방 응답을 확인했다. 반복 갱신·종료 조건상 장시간 연결이 가능하다. 패킷당 최대1238바이트다. 배포 ZIP에는 Portal 실행기를 동봉하지 않는다. | 버전 변경 때 실제 바이너리·기록 계약·고지를 재확인한다. 바이너리를 직접 포함·재배포하는 방식으로 바꾸면 의존성 고지도 검수한다. 공개 배포 전 실제 게임·다른 회선 호환성과 공개 relay 운영 정책을 확인한다. 장시간 실측은 구현 진행의 필수 조건이 아니다. |
| UPnP 자동 연결 | 로컬 공유기의 유한 UDP 임대 경로다. 공인 IPv4와 IGD 지원이 필요하며 CGNAT을 해결하지 않는다. 기존 매핑 보존·세션 소유 매핑 해제·임대 갱신을 구현했다. 가짜 SOAP 시험은 통과했으나 실제 공유기에서 임대·외부 참가 성공은 미검증이다. | 실제 회선 시험 및 호환성 표현을 정할 때 확인한다. |
| 이전 EOS/EasyTier 조사 | 양쪽 앱 방식은 현재 방장 전용 기본안에서 제외했다. 해당 SDK·엔진을 현 앱 배포물에 포함하지 않는다. 이전 확인을 현재 통신 성공이나 무조건적인 서비스 허가로 확대하지 않는다. | 다시 도입할 때 RES의 C068·C069와 실제 배포 구성을 재확인한다. |
| 공개 mkxp-z 엔진 소스 참고 | 공개 저장소의 GPL-2.0 표기와 COPYING을 확인하고 v2.4.2의 설정·INI 읽기 코드를 별도 연구 폴더에 보존했다. 해당 코드를 앱에 복사하거나 엔진을 앱에 재배포하지 않았다. | 엔진 자체를 변경·포함·재배포하는 범위로 바꿀 때 해당 라이선스와 실제 배포본의 관계를 다시 확인한다. |
| iced-x86 1.22.0 진단 도구 | npm 패키지의 MIT 고지를 보존하고 task-owned `.tools/diagnostics`에서만 정적 디스어셈블 진단에 사용했다. 게임 코드·자산 원문을 모델에 제공하는 용도로 쓰지 않았다. 앱·실행본에 포함하지 않는다. | 도구 코드·바이너리를 복제·배포하는 경우 해당 MIT 고지를 함께 보존한다. |

공식 근거:

- [제작자 배포 영상과 설명](https://www.youtube.com/watch?v=R3EeNb3xMjA), [주 배포 폴더](https://drive.google.com/drive/folders/1gjmS4cIdVoPdNL76YE6Ph6RHdfbaP4Lh), [제작자 대체 폴더](https://drive.google.com/drive/folders/1jVf0acXbqN0e3Z-dBTmFbQtTeRM1ccVG?usp=sharing).
- [playit 약관](https://playit.gg/terms/), [고정 에이전트 LICENSE](https://github.com/playit-cloud/playit-agent/blob/bddcbed5e31e697f3b5793dedc05e934faaf6207/LICENSE.txt), [공식 포럼의 API 키 범위 논의](https://discuss.playit.gg/t/account-level-api-key/5704).
- [.NET Core Runtime 10.0.15 패키지](https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/10.0.15), [Windows Desktop Runtime 10.0.15 패키지](https://www.nuget.org/packages/Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.15), [.NET 지원 정책](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core).
- [UPnP WANIPConnection:2](https://upnp.org/specs/gw/UPnP-gw-WANIPConnection-v2-Service.pdf), [RFC 6598](https://www.rfc-editor.org/rfc/rfc6598), [IANA 특수 IPv4](https://www.iana.org/assignments/iana-ipv4-special-registry/).
- [mkxp-z v2.4.2 소스와 COPYING](https://github.com/mkxp-z/mkxp-z/tree/290ffe1135142d91a40b8f295a7b8e284f432c9a), [설정 읽기 조사](docs/game-startup.md).
- [Pinggy 무료 정책](https://pinggy.io/), [서비스 약관](https://pinggy.io/terms_of_service/), [libpinggy v0.3.2 LICENSE](https://github.com/Pinggy-io/libpinggy/blob/v0.3.2/LICENSE), [실험 결과](docs/pinggy-integration.md).
- [iced-x86 1.22.0](https://www.npmjs.com/package/iced-x86/v/1.22.0), [공식 소스 라이선스](https://github.com/icedland/iced/blob/v1.22.0/LICENSE.txt).
- [Portal 고정 소스](https://github.com/gosuda/portal-tunnel/tree/406effdf23e4101b14eea36bb8f4a408398fd9b4), [v2.8.0 MIT](https://github.com/gosuda/portal-tunnel/blob/v2.8.0/LICENSE), [공식 배포](https://github.com/gosuda/portal-tunnel/releases/tag/v2.8.0), [UDP 실제 시험](docs/portal-relay.md).

변경 기록:

- 2026-12-01: 사용자가 지정한 새 Git 저장소로 앱 소스·라이선스·확인 근거를 전달했다. 원본 게임·개발 SDK·인증 정보·빌드 결과는 Git 소스에 포함하지 않았다. 계정 생성·제공자 연락·공개 배포는 수행하지 않았다.
- 2026-12-01: 원본 수정 없이 긴 경로 시작 오류의 해결과 서버 종료 후 게임 생존·핵심 해시 유지를 확인했다. 게임 장면·저장·외부 참가·자동 방 생성은 미검증이다. Playit guest 지원 종료 결과와 Pinggy 60분 제한·제품 제외, 연구 전용 진단 도구의 조건을 추가했다.
- 2026-12-01: Portal 공개 relay의 무가입 UDP 경로를 시험했다. 시간당 강제 종료 대신 갱신되는 임대 경로를 관측했으며 1238바이트 한도·운영자별 정책·게임 검증 경계를 추가했다. 제품 통합·배포·서비스 연락은 수행하지 않았다.
- 2026-12-01: 게임·서버 원문을 모델에 주지 않는 선택 운영 메타데이터·비실행 AST로 정상 UDP 분할 상한1200/1009바이트를 확인했다. 원문을 평가·실행하지 않았으며 전역 경로 보장·실제 게임 통신 검증으로 확대하지 않는다.
- 2026-12-01: 사용자 지적에 따라 장시간 연결 가능성은 소스의 반복 갱신·종료 조건과 한 번의 실제 갱신으로 판단 가능함을 명시했다. 장시간 실측을 구현 진행의 필수 조건으로 취급하지 않는다.
- 2026-12-01: 사용자 요청으로 Portal을 앱 기본 연결에 통합했다. 공식 실행기 자동 취득·검증과 비밀을 출력하지 않는 수명 관리를 구현했다. 실제 HostingSession·원본 서버·원본 게임 창과 공개 중계의 두 합성 클라이언트 등록·같은 방 응답·정리·원본 해시를 검증했다. 게임 메뉴 조작 도구 초기화 실패로 실제 원본 클라이언트 참가·자동 방 생성은 미검증이다.
- 2026-12-01: 후속 사용자 조작으로 방장의 원본 게임 방 생성·접속 성공을 확인했고 동일 시각 원본 서버의 connected_created_cluster 이벤트와 대조했다. 생성 안내는 확인키 대기 메시지였으며 입력 후 진행됐다. 참가자의 실제 원본 게임 입장·다른 물리 회선·자동 방 생성은 별도다.
