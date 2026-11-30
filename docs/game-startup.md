# 긴 설치 경로의 게임 시작 오류와 해결

확인일: 2026-12-01. 원본 게임의 148자 실행 파일 경로에서는 프로세스 생성 시 작업 디렉터리를 올바르게 지정해도 게임이 스스로 부모 폴더로 이동했다. 이어 `Could not read Game.ini`와 빈 제목 변환 오류가 발생했다. 원본 Game.ini는 비어 있지 않은 ASCII 112바이트였으므로 인코딩 오류로 수정할 사안이 아니었다.

## 원인 근거

공개 [mkxp-z v2.4.2 main.cpp](https://github.com/mkxp-z/mkxp-z/blob/290ffe1135142d91a40b8f295a7b8e284f432c9a/src/main.cpp)는 SDL_GetBasePath로 실행 폴더를 고른다. 배포 실행 파일의 해당 네이티브 경로는 128 wide character 버퍼의 GetModuleFileNameExW 결과가 128일 때만 버퍼를 늘렸다. 이 Windows 환경의 실제 API 시험에서는 긴 경로가 잘리며 **127**이 반환됐다. 따라서 잘린 경로에서 파일명을 제거하면서 실제 설치 폴더 대신 부모 폴더를 선택했다. [정상 SDL 구현](https://raw.githubusercontent.com/libsdl-org/SDL/SDL2/src/filesystem/windows/SDL_sysfilesystem.c)은 버퍼 길이보다 하나 작은 결과까지 고려한다.

실제 PSAPI 시험 결과는 [path-api.json](evidence/path-api.json), 두 실행 방식의 관측 요약은 [game-startup.json](evidence/game-startup.json)에 보존했다. 같은 표시 버전의 공개 엔진 소스와 배포 바이너리의 빌드 동일성 전체를 입증한 것은 아니다. 게임 스크립트·자산 원문은 모델에 제공하지 않았다.

## 앱의 실행 방식

`GameLaunchView`는 알려진 원본 배포본의 실행 경로가 128자 이상일 때 `%LOCALAPPDATA%/PokemonPartyHelper/r/<설치경로 식별자>`에 짧은 실행 폴더를 준비한다.

- 실행 파일·런타임 DLL·설정은 같은 볼륨이면 hard link, 지원하지 않으면 바이트가 같은 복사본을 사용한다. 원본에 패치를 적용하지 않는다.
- 자료 하위 폴더는 NTFS junction으로 원본을 연결한다. 게임 폴더 전체를 junction으로 바꾸는 방식은 이미지 경로가 긴 원본으로 해석되어 효과가 없었다.
- 앱 소유 marker와 실제 디렉터리를 검사하며, 다른 목적지로 바뀐 캐시·자료 링크를 거절한다. 원본 파일 교체는 다음 실행 준비 때 확인한다. 같은 Windows 경로의 대소문자·끝 구분자 차이는 같은 설치로 취급한다.
- 호스팅 종료 후 게임이 계속 실행될 수 있으므로 실행 캐시는 유지한다. 정리 과정에서 원본 폴더를 재귀 삭제하지 않는다.
- mkxp.json의 명시적 `windowTitle`을 우선하고 Game.ini 제목은 그다음에 사용한다. 원본 설정의 실제 제목은 `Pokemon Party!`다.

## 실제 확인과 남은 범위

긴 원본 경로의 직접 실행과 폴더 전체 junction 실행은 부모 폴더로 이동하고 INI 오류가 재현됐다. 짧은 실제 이미지 경로에서는 50초 진단 동안 실행 폴더가 유지되고 설정된 창 제목이 관측됐으며 해당 시작 오류가 나오지 않았다. 진단은 자신이 시작한 게임만 제한 시간 후 정리했다.

제품 `GameRuntime`으로도 원본 서버 UDP 수신 → 짧은 경로 준비 → 설정된 게임 창 제목을 확인했다. 서버를 중지한 후 게임 생존과 Game.exe·Game.ini·mkxp.json·Server.rb·config.ini의 실행 전후 해시 일치를 확인했다. [실제 실행 기록](evidence/original-game-startup.txt). 이 테스트가 끝난 뒤 자신이 시작한 시험 게임만 정리했다.

기본 저장 모듈의 선택 운영 메타데이터는 `System.data_directory`를 사용하고 원본 mkxp.json의 `dataPathApp`은 유지된다. 공개 엔진에서 이는 SDL_GetPrefPath로 이어지므로 실행 경로 단축만으로 기본 저장 루트가 바뀐다는 근거는 없다. 다만 **실제 저장·재시작·불러오기와 모든 상대경로 쓰기는 미검증**이다. 다른 볼륨의 복사 fallback도 해당 범위를 추가 확인해야 한다.

프로세스·제목 관측은 실제 게임 장면이나 방 생성 성공의 증거가 아니다. 이번 후속 조사에서는 컴퓨터 제어 도구가 초기화 오류로 실행되지 않아 새 UI 관측을 수행하지 못했다. 원본 실행 파일·INI·게임 스크립트·전역 로케일은 변경하지 않았다.
