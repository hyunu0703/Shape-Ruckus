# Start 계정 인증 설정 및 검증

## PC 실행판 이메일·비밀번호 인증

- Firebase Authentication에서 이메일/비밀번호 로그인을 활성화한다.
- `Assets/Scenes/Start.unity`를 열고 `MenuCanvas → Start Menu UI → Desktop Firebase Api Key`에 사용할 Firebase 프로젝트의 공개 API 키를 입력한다. WebGL과 계정을 공유하려면 같은 Firebase 프로젝트의 키를 사용한다.
- 키에 API 제한을 두는 경우 Identity Toolkit API와 Secure Token API에 대한 PC 앱의 HTTPS 요청을 허용한다. PC 요청에는 웹사이트 리퍼러가 없으므로 웹사이트 전용으로 제한된 키와는 별도로 구성한다.
- Unity Editor와 Windows 실행판에서 회원가입 후 로그인, 신규 닉네임 등록, 로비 진입을 확인한다. 인증 토큰은 메모리에만 보관하며 Photon에는 기존 Shared 로비 연결을 사용한다.

## 현재 WebGL 이메일·비밀번호 인증

- Firebase Authentication의 **이메일/비밀번호** 로그인 제공업체를 활성화한다. WebGL은 Firebase REST의 `accounts:signUp`과 `accounts:signInWithPassword`를 사용한다.
- 개발용 WebGL의 `index.html`에서는 `shape-ruckus-auth.js`보다 앞에서 `window.ShapeRuckusAuthConfig = { firebase: { apiKey: 'Firebase Web App 공개 API 키' } }`를 설정한다.
- 닉네임은 별도 화면에서 받고 Firebase Authentication의 `displayName`에 저장한다. 닉네임 중복 예약은 적용하지 않는다.
- 이메일 로그인과 닉네임 등록 후 기본 Fusion 인증으로 기존 Shared 로비에 접속한다. 방 생성과 참가는 로비의 Runner를 재사용한다. Photon App에서 익명 접속을 허용해야 하며, Firebase 토큰은 Photon에 전달하지 않는다.
- 계정 이메일은 권한이 있는 관리자가 Firebase Authentication의 사용자 목록에서 확인할 수 있다. 앱은 비밀번호를 Firebase 인증 요청에만 사용하며 Firestore, Photon, 로그에 저장하지 않는다. 사용자 목록에는 비밀번호 원문이 표시되지 않는다.

## 이전 Custom Token 구성 참고

이 변경은 Start 로그인·회원가입·닉네임 등록과 기존 Photon 접속 인증만 추가한다. 자동 매칭·봇·계정 복구·닉네임 변경·기존 닉네임 이관은 포함하지 않는다. 운영 콘솔 변경, 과금 활성화, 배포, 커밋, 푸시는 수행하지 않는다.

## 구성과 상태 소유권

- `Backend/FirebaseAuth/functions/index.js`: Functions 2세대 HTTPS `api`, Node.js 22, `asia-northeast3`
- `service.js`: Argon2id 비밀번호 검증, pending UID 복구, Firestore 트랜잭션, 공유 요청 제한
- `name-rules.js`: 기존 `OnlineNameRules`·`OnlineNameFilter`의 서버 정책 사본. 기존 목록 변경 시 이 사본과 대표 벡터를 함께 갱신한다. 목록 라이선스는 `functions/OnlineNameFilter-LICENSE.txt` 참고
- `StartAuthSession`: 현재 Firebase UID·서버 확정 프로필 및 단일 브리지 요청의 수명
- `StartMenuUI`: 세 패널과 입력 잠금·오류·기존 페이드 표시
- `SharedSession`: 서버 확정 닉네임을 기존 참가자 경로에 전달, 모든 새 Photon 접속에 Custom Auth 사용

`loginIds/{idKey}`는 서버만 읽는다. 아이디는 ASCII 소문자 4~20자 키다. 무작위 고정 UID와 Argon2id 해시를 먼저 pending으로 예약하고, 외부 Auth 생성 후 active 및 빈 프로필을 함께 확정한다. 재시도는 같은 비밀번호와 UID만 허용한다. `profiles/{uid}`의 `state:active`, `uid`, `nickname`, `nicknameKey`를 검증하며 누락·손상은 닉네임 없음으로 취급하지 않는다. `nicknameKeys/{base64url(NFC 대문자 UTF-8)}`와 프로필을 한 트랜잭션으로 갱신한다.

비밀번호는 trim·정규화·자동 잘라내기 없이 15~128 유니코드 코드포인트를 서버에서 검사한다. Argon2id는 메모리 19 MiB, 반복 2, 병렬도 1이다. 로그인 아이디가 없어도 같은 설정의 더미 해시를 검증한다. 15분 기준 아이디 로그인 실패 5회, IP 로그인 요청 30회, IP 가입 요청 10회 제한을 Firestore에 저장한다. 해시 계산 전에 제한을 예약하므로 동시에 도착한 요청도 제한을 우회하지 않는다. 성공한 로그인만 해당 아이디 제한을 초기화한다.

브라우저는 공식 Firebase JS SDK 12.0.0을 CDN에서 로드하고 `inMemoryPersistence`를 사용한다. localStorage·PlayerPrefs에 계정이나 토큰을 저장하지 않는다. `/login`의 custom token은 JS SDK 교환에만 쓰며, 보호 API와 Photon에는 `getIdToken`으로 받은 Firebase ID 토큰만 전달한다. Photon에 보낼 때 강제 갱신하며 토큰을 URL에 넣지 않는다. 토큰을 갱신할 수 없으면 익명 연결로 대체하지 않는다. 기존 Runner로 방을 시작할 때도 `StartGameArgs.AuthValues`를 전달한다.

## 로컬 Emulator 실행

필수 도구: Node.js 22, npm, Firebase CLI, CLI가 지원하는 Java 런타임. 테스트는 `demo-shape-ruckus-auth`만 사용한다. Firebase 계정 로그인이나 실제 서비스 계정 JSON은 필요하지 않다.

```powershell
cd C:\Unity\Shape-Ruckus\Backend\FirebaseAuth\functions
npm install --package-lock=false
cd ..
firebase emulators:start --only auth,firestore --project demo-shape-ruckus-auth
```

다른 PowerShell에서:

```powershell
cd C:\Unity\Shape-Ruckus\Backend\FirebaseAuth\functions
$env:FIRESTORE_EMULATOR_HOST = '127.0.0.1:8080'
$env:FIREBASE_AUTH_EMULATOR_HOST = '127.0.0.1:9099'
$env:GCLOUD_PROJECT = 'demo-shape-ruckus-auth'
node --test test/service.test.js test/http.test.js test/bridge.test.js
```

`service.test.js`는 실제 Auth·Firestore Emulator에서 동시 가입, 중간 실패 후 동일 UID 복구, 다른 비밀번호의 예약 탈취 방지, 닉네임 경쟁·대소문자·NFC·멱등 재시도, 프로필 손상, 제한 공유·초기화, ID 토큰 교환·잘못된 프로젝트·만료·비활성 계정, Rules 차단을 검사한다. `http.test.js`는 같은 서버 앱을 로컬 HTTP 포트에 열고 API·CORS·본문 제한·Photon 규격 응답을 검사한다. `bridge.test.js`는 SDK 테스트 더블로 브라우저 브리지 상태 흐름을 검사한다. 브라우저 자체 또는 Photon 서버 연결 검증을 대신하지 않는다. Emulator 환경 변수 없이 실행하면 Emulator 검사가 **skip**되므로 통과로 계산하지 않는다.

Functions Emulator까지 브라우저에 연결하려면 `functions/.env.local`에 허용 origin을, `functions/.secret.local`에 **로컬 테스트 전용** `PHOTON_AUTH_SECRET`, `AUTH_RATE_SECRET` 두 값을 각각 32자 이상으로 지정하고 `--only auth,firestore,functions`로 시작한다. 실제 비밀값은 사용하지 않는다. 두 파일은 Git에서 제외된다. 브라우저 API base는 `http://127.0.0.1:5001/demo-shape-ruckus-auth/asia-northeast3/api`다.

## WebGL 공개 환경 설정

`Assets/WebGLTemplates/ShapeRuckus/TemplateData/shape-ruckus-auth.js`의 첫 설정은 기본 `null`이다. 설정이 없으면 인증을 거부한다. 아래 **공개 값만** 해당 빌드의 `index.html`에서 auth 스크립트 로드 전에 지정하거나 템플릿 JS 상단에 지정한다. 개발·운영 빌드는 각각 별도 설정을 사용하고 같은 Firebase 프로젝트의 Auth·Functions를 연결한다.

```javascript
window.ShapeRuckusAuthConfig = {
  environment: 'emulator', // 실제 개발 Firebase: 'development', 운영: 'production'
  firebase: {
    apiKey: 'fake-api-key',
    authDomain: 'demo-shape-ruckus-auth.firebaseapp.com',
    projectId: 'demo-shape-ruckus-auth'
  },
  apiBase: 'http://127.0.0.1:5001/demo-shape-ruckus-auth/asia-northeast3/api',
  authEmulator: 'http://127.0.0.1:9099' // 실제 환경에서는 이 속성 제거
};
```

Emulator 모드는 `demo-` 프로젝트와 localhost API만 허용한다. 실제 개발 Firebase에서는 관리자가 승인한 별도 프로젝트의 Web App 공개 config와 HTTPS `api` URL을 넣는다. CDN 접근이 필요하며 CSP를 운영에서 사용한다면 gstatic SDK와 해당 Firebase Auth·Functions 도메인을 허용해야 한다. 서비스 계정 JSON, Photon 공유 비밀, 실제 비밀번호·토큰은 이 설정·Unity·Git에 넣지 않는다.

Start Inspector 참조는 씬에 연결되어 있어 수동 재연결이 필요 없다. WebGL의 계정 필드는 이름 필터 없이 브라우저 password 입력을 별도로 사용한다. 닉네임은 기존 `WebGLNameInput`과 한글 IME 정책을 사용한다. Editor의 로그인 설정은 위 PC 실행판과 같다.

## 관리자가 설정할 Firebase 항목

1. 승인된 개발 프로젝트의 Firebase Authentication, Firestore Native, Web App 공개 config 및 허용 도메인 확인. 이메일·전화번호 provider를 로그인 대체 수단으로 만들지 않는다
2. `AUTH_ALLOWED_ORIGINS`: 게시 origin과 명시적인 로컬 개발 origin을 쉼표로 구분. 경로·와일드카드 제외. 개발·운영 프로젝트별 분리
3. Secret Manager의 `PHOTON_AUTH_SECRET`, `AUTH_RATE_SECRET`: 각각 독립적인 무작위 32자 이상 값. 런타임만 읽도록 권한 부여. rate secret 변경 시 기존 제한 키가 바뀌는 점 고려
4. 런타임 서비스 계정에 필요한 Auth 사용자 생성·조회·토큰 서명과 Firestore 권한만 부여. 외부 서비스 계정 키 파일을 클라이언트나 Git에 배포하지 않음. 운영에서 토큰 서명에 필요한 IAM 권한도 확인
5. `firestore.rules`의 직접 접근 전면 차단 적용 범위 확인. 이 Rules는 해당 데이터베이스 전체를 클라이언트로부터 차단하므로 기존 데이터베이스에 다른 앱이 있으면 별도 프로젝트를 사용. `authRateLimits.expiresAt` TTL 정리는 선택 설정이며 제한 만료 판정은 TTL 삭제 지연과 무관
6. 직접 Functions v2 HTTPS endpoint를 사용. 서버는 Google 관리 프록시 한 홉만 신뢰하고 요청 제한에 오른쪽의 플랫폼 추가 IP를 사용. 클라이언트가 임의로 보내는 왼쪽 X-Forwarded-For는 사용하지 않음. 추가 CDN·프록시를 넣으면 신뢰 경로를 별도로 검증해야 함. Emulator는 socket IP만 사용
7. Photon 서버 측 secret은 callback query에 포함되므로 **연결 전에** 플랫폼 접근 로그·프록시·추적 수집에서 `/photon-auth` URL query와 요청 본문을 저장하지 않도록 로그 제외/삭제 정책 확인. 애플리케이션 코드는 요청·토큰·비밀번호·해시·SDK 예외를 로깅하지 않음

이 작업에서는 위 콘솔 설정, 프로젝트 생성, 과금 활성화, 배포를 실행하지 않는다. 계정 복구·비밀번호 초기화 기능이 없으므로 운영 공개 전에 별도 복구 정책을 결정해야 한다.

## 관리자가 설정할 개발 Photon 항목

1. 운영 앱과 분리된 승인된 Fusion 개발 App ID 사용. 본 작업은 기존 App ID 파일을 수정하지 않음. 개발 검증용 임시 프로젝트에서만 관리자가 해당 ID 선택
2. Custom Authentication provider URL을 `https://<개발 Functions endpoint>/api/photon-auth`로 설정
3. Dashboard의 서버 전용 static key/value에 `secret`을 추가하고 개발 Functions의 `PHOTON_AUTH_SECRET`과 동일하게 설정. Unity의 AuthGetParameters나 클라이언트 설정에 추가하지 않음
4. **Allow anonymous clients 끄기**, 인증 서비스 오류·접속 불가 시 **접속 거부** 선택
5. 실제 Firebase ID 토큰을 POST JSON `idToken`으로 받아 callback이 UID·토큰 폐기/만료·프로젝트·활성 프로필·닉네임 인덱스를 확인하는지 검증. 성공은 `{ResultCode:1,UserId:검증된UID}`, 거부는 `ResultCode:2`

Photon 서버는 로컬 Emulator에 직접 접속할 수 없다. 로컬 HTTP callback 테스트 성공을 실제 Photon 개발 앱 연결 성공으로 간주하지 않는다. 승인된 개발 HTTPS 서비스와 앱 설정이 준비된 뒤에만 실접속 테스트를 진행한다.

## Unity 및 실제 브라우저 재검증

임시 프로젝트로 Assets·Packages·ProjectSettings를 복사하고 `UnityVerification.cs`를 복사본의 `Assets/StartAuthVerification/Editor/`에 넣는다. 프로젝트 루트의 `name-vectors.tsv`에 `입력<TAB>true/false` 대표 벡터를 준비하고 Unity 6000.3.23f1에서 `-batchmode -executeMethod UnityVerification.Run`으로 실행한다. 검사는 저장 없이 Start 씬 참조와 첫 로그인 패널, 회원가입 Enter, 실패 후 입력 잠금 해제·비밀번호 제거, 뒤로 가기와 계정 정리, 클라이언트/서버 대표 닉네임 판정을 확인한다.

WebGL 빌드 대상은 `Temp/StartAuthWebGL/` 등 임시 폴더로 지정한다. `web/Build/`에는 쓰지 않는다. 실제 PC·모바일 브라우저에서 다음을 확인해야 한다:

- 가입 성공 시 로그인으로 복귀하며 아이디만 유지, 잘못된 인증·중복·429·단절 문구와 재시도
- 신규 프로필만 닉네임 표시, 기존 계정은 생략, 다른 브라우저에서도 같은 UID와 닉네임
- IME·붙여넣기·비밀번호 공백/마스킹·터치 키보드·Enter, 처리 중 화면 변경과 중복 제출 차단
- 등록 성공 후 씬 이동만 실패한 경우 같은 세션에서 이동만 재시도
- 로그아웃 직후 늦은 응답과 다른 계정 로그인 간 격리, 새로고침은 로그인부터 시작
- 실제 개발 Photon 인증 거부, 정상 로비·방 생성·참가·방 나가기·재시도·기존 경기 시작
- MainMenu 뒤로 가기는 Photon 종료 후 Firebase 로그아웃, 방 나가기는 계정 유지

## 운영 전환 영향과 복구

운영 전환은 이번 작업 밖이다. 향후 승인된 전환에서는 Firebase·Photon 설정과 새 빌드를 개발 환경에서 함께 검증한 후 적용한다. 익명 접속을 끄는 순간 기존 인증 없는 WebGL 빌드는 같은 Photon 앱에 접속하지 못한다. 기존 hidden nickname 예약 방의 이름은 새 영구 소유권으로 자동 이관되지 않는다. 기존 빌드와 신규 빌드를 장기간 공존시키려면 개발 검증 후 별도 Photon 앱을 쓰는 전환을 검토한다.

장애 시 새 진입을 중지하고 마지막 정상 빌드와 그 빌드에 대응하는 Photon 앱/인증 옵션을 함께 복원한다. 기존 anonymous 옵션을 다시 켜는 복구는 UID 보장을 없애므로 관리자의 명시적 운영 판단이 필요하다. Firestore의 활성 계정·닉네임 인덱스를 삭제하거나 UID를 재생성하지 않는다. pending 가입은 같은 비밀번호의 재등록 또는 첫 로그인으로 복구한다. 응답 유실 후 가입 409이면 로그인으로 확인한다. secret 교체는 Functions와 Photon 설정을 함께 맞추며, 잘못된 설정 동안에는 접속을 거부한다.

## 근거 문서

- [Firebase Web Custom Auth](https://firebase.google.com/docs/auth/web/custom-auth), [ID 토큰 검증](https://firebase.google.com/docs/auth/admin/verify-id-tokens)
- [Firestore 트랜잭션](https://firebase.google.com/docs/firestore/manage-data/transactions), [Functions 런타임](https://firebase.google.com/docs/functions/manage-functions)
- [Photon Custom Auth와 Dashboard 정적 매개변수·POST](https://doc.photonengine.com/realtime/v5/connection-and-authentication/authentication/custom-authentication), [Fusion Custom Auth](https://doc.photonengine.com/fusion/v2/manual/connection-and-matchmaking/authentication/custom-authentication)
- [Cloud Functions 프록시 헤더](https://docs.cloud.google.com/functions/docs/reference/headers), [Express 프록시 신뢰 설정](https://expressjs.com/guide/behind-proxies/)
- [OWASP Argon2id 비밀번호 저장](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)
