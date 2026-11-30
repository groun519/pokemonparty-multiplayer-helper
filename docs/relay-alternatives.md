# 60분 제한 이후의 관리형 UDP 후보

확인일: 2026-12-01. 방장만 도우미를 설치하고 참가자는 원본 게임으로 일반 UDP 주소에 접속한다. 사용자 웹 가입·수동 네트워크 설정·자체 중계 서버 운영·60분 강제 종료를 요구하는 경로는 제품 기본안으로 삼지 않는다. 아래는 제공자 원문에 근거한 후보 구분이며 채택·실제 게임 성공을 뜻하지 않는다.

| 후보 | 원문에서 확인한 것 | 현재 판단 |
| --- | --- | --- |
| Portal v2.8.0 공개 relay | 무가입 공개 UDP·2소켓6회 왕복·동일 주소 자동 갱신·정리를 확인했고 앱의 기본 경로로 통합했다. 원본 서버의 두 합성 참가자 등록·같은 방 snapshot 응답도 확인했다. | 자료 기준으로 장시간 연결이 가능하다. payload 한도의 정상 송신 정적 근거가 있다. 실제 게임 화면·별도 회선·운영 조건 확인은 남는다. 장시간 실측은 구현의 필수 조건이 아니다. [검증 기록](portal-relay.md). |
| Playit guest API | 실제 빈 JSON 요청 1회가 `NoLongerSupported`로 거절됐다. | 해당 무가입 최초 발급 경로는 현재 사용 불가. 다른 제공자 계약·self-managed 방식은 별도 미확인. |
| Pinggy Free | 익명 공개 UDP 한 세션의 두 소켓·여섯 패킷 왕복은 성공했다. 공식 무료 제한은 최대 60분이고 새 연결 주소가 바뀐다. | 사용자 요구로 제외. 실험으로 격리했으며 기본 앱에는 연결하지 않는다. |
| Openport.io | 공식 client 2.3.0 문서는 TCP와 같은 포트의 UDP 지원을 명시한다. 공식 무료 요금은 월 10MB, 1일 connection timeout, API 없음이다. | 60분보다 길다는 이유로 무제한 연결로 채택하지 않는다. 무료 데이터·시간 제한이 있고 유료 구매는 하지 않았다. |
| Openport.pw | 별개 제공자다. 공식 홈은 무가입·지속 public port·동시 TCP/UDP·CGNAT 통과를 안내하고 시간 상한은 기재하지 않는다. | 아직 후보. 게시된 설명만으로 무제한 운영·클라이언트 배포 권한을 확정하지 않는다. 현재 환경에서 홈·공식 installer GET이 Node `ECONNRESET` 및 Windows 기본 HttpClient 오류였고 공개 GitHub source를 찾지 못했다. 설치·실행·터널 발급은 하지 않았다. |
| FreeFrp.com 공개 노드 | 제공자가 public FRP 노드, 일반 UDP, 공개 샘플 인증 정보와 사용 가능한 포트를 안내한다. 같은 원문은 테스트·학습 전용, SLA 없음, IP 변경 가능성을 명시한다. | 무가입 기술 시험 후보는 있으나 제품 기본 경로로 도입하지 않는다. 시험·학습 허용을 사용자용 서비스 제공 허가로 확대하지 않는다. 실제 연결 시험 전. |
| Port Buddy | 일반 UDP와 무료 전송을 안내하지만 공식 인증 절차는 계정 로그인 → 대시보드 API token 생성 → CLI 초기화다. | 현재 무웹 최초 설정 요구에 맞지 않는다. 새 계정을 만들지 않았다. |
| Localtonet | 공식 시작 절차가 계정 생성·AuthToken·대시보드 터널 생성이다. 현재 공식 무료 UDP는 세션당 30분, 월 1GB다. | 현재 기본 절차로 채택하지 않는다. |
| NodeLane Tunnel | 익명 HTTP/TCP/UDP는 최대 60분이며 시간 제한을 없애려면 계정의 고정 터널이 필요하다. | 익명 경로의 강제 종료 때문에 제외했다. |
| Portmap.io | UDP 1개 규칙·무제한 대역폭 무료 플랜이 있으나 공식 절차는 가입·개인 OpenVPN 설정·클라이언트 설치·규칙 생성이다. | 방장 전용 네트워크 구조 자체는 가능하지만 무웹 최초 설정 경로를 확보하지 못했다. |

공식 원문:

- [Openport.io 요금](https://openport.io/pricing), [client 2.3.0 UDP 사용](https://openport.readthedocs.io/en/latest/usage.html), [이전 client의 양쪽 UDP 변환 절차와 최신 안내](https://openport.readthedocs.io/en/latest/recipes_forwarding_udp.html).
- [Openport.pw 홈페이지](https://openport.pw/), [공식 Windows installer URL](https://openport.pw/install.ps1), [공식 Linux/macOS installer URL](https://openport.pw/install.sh), [공식 CMD installer URL](https://openport.pw/install.cmd). 스크립트를 실행하지 않았으며 로컬에서 원문도 가져오지 못했다. 후속으로 웹 도구에서 이 세 정확한 URL을 다시 열었지만 모두 접근 불가를 반환했다. 홈페이지의 GUI link는 같은 도메인의 `OpenPort.exe`를 가리키며 연결되는 공식 GitHub 배포 링크는 확인하지 못했다. [최종 installer 읽기 결과](evidence/openport-pw-installer-read.json)
- [FreeFrp.com 공개 노드 안내](https://www.freefrp.com/), [FRP 공식 프로젝트](https://github.com/fatedier/frp).
- [Port Buddy 인증](https://portbuddy.dev/docs/authentication), [UDP를 안내하는 공식 홈](https://portbuddy.dev/).
- [Localtonet 시작 절차](https://localtonet.com/documents).
- [Localtonet 현재 무료 제한](https://localtonet.com/ko/documents/plans-and-balance), [NodeLane 공식 안내](https://tunnel.nodelane.net/), [Portmap 공식 절차](https://portmap.io/).
- [Portal 고정 소스와 공개 relay 안내](https://github.com/gosuda/portal-tunnel/tree/406effdf23e4101b14eea36bb8f4a408398fd9b4), [공식 v2.8.0 배포](https://github.com/gosuda/portal-tunnel/releases/tag/v2.8.0), [UDP 공식 문서](https://github.com/gosuda/portal-tunnel/blob/406effdf23e4101b14eea36bb8f4a408398fd9b4/docs/src/routes/tcp-udp-tunneling/%2Bpage.md).
- [Pinggy 공식 무료 제한](https://pinggy.io/), [실험 결과와 배포 조건](pinggy-integration.md).

후속 조사에서 **Portal 공개 relay로 무가입 UDP 발급·왕복·자동 갱신을 확인했다.** 이전의 "쓸 수 있는 기술 경로 자체를 찾지 못했다"는 단계에서는 진전했다. 다만 이를 실제 게임·다른 회선·장기 운영·공개 제품 제공까지 검증한 것으로 확대하지 않는다. CGNAT 환경의 원본 게임에 일반 UDP로 접속시키려면 공용 UDP ingress를 제공하는 외부 경로가 필요하며, 양쪽 SDK를 전제로 하는 EOS 전달안을 그대로 대신 사용할 수 없다.

Openport.pw의 홈페이지에 있는 Rathole 사용 설명만으로 stock Rathole의 서버 주소·제어 포트·service 이름·개별 발급 token을 알아낼 수는 없다. 공개된 installer 원문이나 해당 제공자의 문서가 없으므로 내부 등록 API를 추측하거나 임의의 제어 포트에 접속하지 않았다. 따라서 클라이언트를 검증된 upstream Rathole로 교체한 시험도 아직 성립하지 않는다.

원문·해시는 RES의 `research/pokemon-party-companion/sources/relay-alternatives-2026-12-01`에 보존했다. 이 보고서는 공개 설치 명령을 실행하라는 지시가 아니며, 개인 계정·공개 노드 키·공유기·방화벽·결제 설정을 변경하지 않았다.
