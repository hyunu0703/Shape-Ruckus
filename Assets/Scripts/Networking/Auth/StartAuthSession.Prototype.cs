#if UNITY_EDITOR || UNITY_WEBGL
using System;
using System.Threading.Tasks;
#if UNITY_EDITOR
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
#else
using System.Runtime.InteropServices;
#endif

/// <summary>
/// Firebase 모의 재화 지급과 상품 구매 요청
/// </summary>
public sealed partial class StartAuthSession
{
    // 공통 모의 지급 브리지 계약
    private const string PrototypeGrantAction = "prototype-grant";

#if UNITY_WEBGL && !UNITY_EDITOR
    // 웹 템플릿에서 확인한 로컬 테스트 모드
    [DllImport("__Internal")] private static extern int SRAuthUsesFirebaseEmulator();
    [DllImport("__Internal")] private static extern int SRAuthSupportsPrototypeShop();
    internal bool UsesFirebaseEmulator => SRAuthUsesFirebaseEmulator() != 0;
    internal bool SupportsPrototypeShop => SRAuthSupportsPrototypeShop() != 0;
#endif

#if UNITY_EDITOR
    // 에디터의 모의 지급은 로컬 Emulator 세션에서 사용
    internal bool SupportsPrototypeShop => UsesFirebaseEmulator;

    // 플레이 시작 전에 Emulator 사용 상태 전환
    [MenuItem(PrototypeMenu)]
    private static void ToggleFirebaseEmulator()
    {
        // 다음 Start 씬 초기화에 적용할 에디터 설정 저장
        EditorPrefs.SetBool(PrototypePreference, !EditorPrefs.GetBool(PrototypePreference));
    }


    // 메뉴 선택 상태 표시 및 플레이 중 전환 차단
    [MenuItem(PrototypeMenu, true)]
    private static bool ValidateFirebaseEmulatorMenu()
    {
        // 환경 혼용 방지를 위한 세션 시작 전 설정 제한
        Menu.SetChecked(PrototypeMenu, EditorPrefs.GetBool(PrototypePreference));
        return !EditorApplication.isPlayingOrWillChangePlaymode;
    }
#endif


    // 서버 지급 및 현재 계정의 Firestore 잔액 갱신
    internal async Task GrantPrototypeRewardAsync(string offer, string requestId)
    {
        // 지급 확인 뒤 일반 지갑 조회를 재사용해 Firestore 저장 결과 표시
        string uid = Uid;
        Reply reply = await RequestAsync(PrototypeGrantAction, new Payload { offer = offer, requestId = requestId });

        if (uid != Uid || reply.uid != uid)
        {
            throw new InvalidOperationException("CANCELLED");
        }

        await RefreshBalancesAsync();
    }


    // 상품 가격 차감과 보유 등록을 서버의 단일 처리로 요청
    internal Task PurchaseItemAsync(string itemId)
    {
        // 지급과 같은 인증 및 잔액 갱신 경로 사용
        return GrantPrototypeRewardAsync(itemId, Guid.NewGuid().ToString("N"));
    }


#if UNITY_EDITOR
    // 로컬 지급 함수에 현재 계정의 토큰과 재시도 식별자 전달
    private async Task<Reply> RequestPrototypeGrantAsync(Payload payload, int requestId)
    {
        // 모의 지급 요청의 원격 전송 차단
        if (!UsesFirebaseEmulator)
        {
            throw new InvalidOperationException("CONFIG_ERROR");
        }

        string idToken = await RefreshDesktopTokenAsync(Uid, requestId);
        using var request = new UnityWebRequest(PrototypeShopUrl, UnityWebRequest.kHttpVerbPOST);
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
        request.SetRequestHeader("Content-Type", "application/json");
        request.SetRequestHeader("Authorization", "Bearer " + idToken);
        await SendDesktopAsync(request, requestId);

        // 동일 주문으로 재시도할 수 있도록 지급 실패 전달
        if (request.result != UnityWebRequest.Result.Success)
        {
            throw new InvalidOperationException(request.responseCode switch
            {
                401 => "UNAUTHORIZED",
                402 => "INSUFFICIENT_FUNDS",
                _ => "WALLET_UNAVAILABLE"
            });
        }

        return ReadDesktopJson<Reply>(request.downloadHandler.text) ?? throw new InvalidOperationException("WALLET_UNAVAILABLE");
    }
#endif
}
#endif
