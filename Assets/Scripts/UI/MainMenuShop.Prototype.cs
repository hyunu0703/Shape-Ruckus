#if UNITY_EDITOR || UNITY_WEBGL
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 모의 광고와 테스트 구매 확인창
/// </summary>
public sealed partial class MainMenuShop
{
    // 씬의 보상형 광고와 더미 결제 버튼
    [SerializeField] private Button rewardedAdButton;
    [SerializeField] private Button dummyPurchaseButton;

    // 모의 상품 선택과 현재 지급 요청 상태
    private const string MockAdOffer = "mock-ad";
    private const string DummyPurchaseOffer = "dummy-purchase";
    private GameObject prototypeDialog;
    private Button prototypeConfirm;
    private Button prototypeCancel;
    private Button prototypeOrigin;
    private TMP_Text prototypeMessage;
    private TMP_Text prototypeConfirmLabel;
    private TMP_Text prototypeCancelLabel;
    private string prototypeOffer;
    private string prototypeRequestId;
    private bool isPrototypeGrantPending;


    // 기존 왼쪽 카드의 버튼에 지급 흐름과 확인창 연결
    private void ConnectPrototypeShop()
    {
        // Inspector에 연결된 지급 버튼 확인
        if (this.rewardedAdButton == null || this.dummyPurchaseButton == null)
        {
            Debug.LogError("MainMenuShop의 광고 또는 더미 결제 버튼 참조 누락", this);
            return;
        }

        this.rewardedAdButton.onClick.AddListener(() => OpenPrototypeDialog(MockAdOffer, this.rewardedAdButton));
        this.dummyPurchaseButton.onClick.AddListener(() => OpenPrototypeDialog(DummyPurchaseOffer, this.dummyPurchaseButton));
        this.rewardedAdButton.interactable = true;
        this.dummyPurchaseButton.interactable = true;

        // 확인창 표시 동안 배경 버튼의 포인터 입력 차단
        RectTransform overlay = CreatePrototypeRect(this.shop.transform, "Prototype Shop Dialog", 0, 0, 1, 1);
        overlay.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.13f, 0.12f, 0.72f);
        RectTransform panel = CreatePrototypeRect(overlay, "Dialog Panel", 0.25f, 0.32f, 0.75f, 0.68f);
        panel.gameObject.AddComponent<Image>().color = new Color32(251, 248, 232, 255);
        this.prototypeMessage = CreatePrototypeText(panel, "Message", 0.05f, 0.42f, 0.95f, 0.96f);
        this.prototypeConfirm = CreatePrototypeButton(panel, "Confirm Prototype Reward", "", 0.08f, 0.12f, 0.49f, 0.37f);
        this.prototypeCancel = CreatePrototypeButton(panel, "Cancel Prototype Reward", "", 0.51f, 0.12f, 0.92f, 0.37f);
        this.prototypeConfirmLabel = this.prototypeConfirm.GetComponentInChildren<TMP_Text>();
        this.prototypeCancelLabel = this.prototypeCancel.GetComponentInChildren<TMP_Text>();
        this.prototypeConfirm.navigation = new Navigation
            { mode = Navigation.Mode.Explicit, selectOnRight = this.prototypeCancel };
        this.prototypeCancel.navigation = new Navigation
            { mode = Navigation.Mode.Explicit, selectOnLeft = this.prototypeConfirm };
        this.prototypeConfirm.onClick.AddListener(ConfirmPrototypeReward);
        this.prototypeCancel.onClick.AddListener(ClosePrototypeDialog);
        this.prototypeDialog = overlay.gameObject;
        this.prototypeDialog.SetActive(false);
    }


    // 상품 선택에 맞게 완료 또는 취소 입력 준비
    private void OpenPrototypeDialog(string offer, Button origin)
    {
        // 모의 상점이 연결된 주소와 로그인 계정 확인
        this.prototypeOrigin = origin;

        if (!this.session.Auth.SupportsPrototypeShop)
        {
#if UNITY_EDITOR
            ShowPrototypeResult("Play Mode를 종료한 뒤 Shape Ruckus 메뉴에서 Use Firebase Emulator를 켜고 Start 씬을 실행해 주세요.");
#else
            ShowPrototypeResult("모의 상점을 사용하려면 Shape Ruckus 배포 주소에서 로그인해 주세요.");
#endif
            return;
        }

        if (string.IsNullOrEmpty(this.session.Auth.Uid))
        {
            ShowPrototypeResult("Start 씬에서 계정으로 로그인해 주세요.");
            return;
        }

        // 저장 확인을 끝내지 못한 주문을 새 주문보다 먼저 복원
        if (this.prototypeRequestId != null)
        {
            this.prototypeDialog.SetActive(true);
            SelectPrototypeButton(this.prototypeConfirm);
            return;
        }

        this.prototypeOffer = offer;
        bool isAd = offer == MockAdOffer;
        this.prototypeMessage.text = isAd ? "모의 광고\n완료하면 골드 5,000개를 받습니다." :
            "더미 결제 · 19,000￦\n다이아 1,000개를 테스트 구매할까요?\n실제 청구 금액 0원";
        this.prototypeConfirmLabel.text = isAd ? "광고 완료" : "테스트 구매 확인";
        this.prototypeCancelLabel.text = "취소";
        this.prototypeConfirm.gameObject.SetActive(true);
        this.prototypeConfirm.interactable = true;
        this.prototypeCancel.interactable = true;
        this.prototypeDialog.SetActive(true);
        SelectPrototypeButton(this.prototypeCancel);
    }


    // 완료를 누른 상품의 지급과 잔액 갱신 요청
    private async void ConfirmPrototypeReward()
    {
        // 중복 입력 차단 및 응답 실패 시 같은 요청 번호 보존
        if (this.isPrototypeGrantPending || string.IsNullOrEmpty(this.prototypeOffer))
        {
            return;
        }

        this.isPrototypeGrantPending = true;
        this.prototypeRequestId ??= Guid.NewGuid().ToString("N");
        this.prototypeConfirm.interactable = false;
        this.prototypeCancel.interactable = false;
        this.prototypeMessage.text = "Firestore 지갑에 저장 중…";

        try
        {
            await this.session.Auth.GrantPrototypeRewardAsync(this.prototypeOffer, this.prototypeRequestId);

            if (this != null)
            {
                this.session.NotifyChanged();
                ShowPrototypeResult(this.prototypeOffer == MockAdOffer ? "골드 5,000개를 받았습니다." : "다이아 1,000개를 받았습니다.");
            }
        }
        catch (InvalidOperationException exception) when (exception.Message is "UNAUTHORIZED" or "CANCELLED")
        {
            // 세션 무효화 이후 이전 계정의 요청 화면 정리
            if (this != null)
            {
                this.session.NotifyChanged();
                ShowPrototypeResult("계정 세션이 종료되었습니다. 다시 로그인해 주세요.");
            }
        }
        catch (InvalidOperationException exception) when (exception.Message == "SHOP_DISABLED")
        {
            // 클라우드 모의 지급 종료 상태 안내
            if (this != null)
            {
                ShowPrototypeResult("모의 보상 지급이 종료되었습니다.");
            }
        }
        catch (Exception exception)
        {
            // 지급 결과가 불확실할 때 같은 요청으로 Firestore에 재확인
            if (this != null)
            {
                Debug.LogWarning("테스트 재화 지급 확인 실패 · " + exception.Message, this);
                this.prototypeMessage.text = "저장을 확인하지 못했습니다. 잠시 후 다시 확인해 주세요.";
                this.prototypeConfirmLabel.text = "같은 요청 다시 확인";
                this.prototypeCancelLabel.text = "닫기";
                this.prototypeConfirm.interactable = true;
                this.prototypeCancel.interactable = true;
                SelectPrototypeButton(this.prototypeConfirm);
            }
        }
        finally
        {
            this.isPrototypeGrantPending = false;
        }
    }


    // 완료된 지급 또는 로그인 필요 상태 표시
    private void ShowPrototypeResult(string message)
    {
        // 처리 완료 후 닫기만 허용하고 다음 상품 선택 대기
        this.prototypeOffer = null;
        this.prototypeRequestId = null;
        this.prototypeMessage.text = message;
        this.prototypeConfirm.gameObject.SetActive(false);
        this.prototypeCancelLabel.text = "닫기";
        this.prototypeCancel.interactable = true;
        this.prototypeDialog.SetActive(true);
        SelectPrototypeButton(this.prototypeCancel);
    }


    // 확인 전 취소 또는 결과 화면 닫기
    private void ClosePrototypeDialog()
    {
        // 전송 중에만 닫기를 제한하고 미확인 주문은 다시 열 때 복원
        if (this.isPrototypeGrantPending)
        {
            return;
        }

        if (this.prototypeRequestId == null)
        {
            this.prototypeOffer = null;
        }

        this.prototypeDialog.SetActive(false);
        SelectPrototypeButton(this.prototypeOrigin != null ? this.prototypeOrigin : this.backButton);
    }


    // 확인창 또는 이전 상점 입력으로 키보드 초점 이동
    private static void SelectPrototypeButton(Button button)
    {
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(button.gameObject);
        }
    }


    // 상점 배율에 맞춘 테스트 UI 영역 생성
    private static RectTransform CreatePrototypeRect(Transform parent, string objectName, float left, float bottom, float right, float top)
    {
        // 부모 영역에 대한 비율로 씬 해상도 변화 대응
        var element = new GameObject(objectName, typeof(RectTransform));
        element.layer = parent.gameObject.layer;
        var rect = (RectTransform)element.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(left, bottom);
        rect.anchorMax = new Vector2(right, top);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return rect;
    }


    // 기존 상점의 한글 글꼴을 사용하는 안내문 생성
    private TMP_Text CreatePrototypeText(Transform parent, string objectName, float left, float bottom, float right, float top)
    {
        // 뒷면 버튼과 겹치지 않도록 텍스트의 레이캐스트 제외
        RectTransform rect = CreatePrototypeRect(parent, objectName, left, bottom, right, top);
        var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        label.font = this.coins.font;
        label.alignment = TextAlignmentOptions.Center;
        label.color = new Color32(36, 49, 40, 255);
        label.raycastTarget = false;
        label.enableAutoSizing = true;
        label.fontSizeMin = 12;
        label.fontSizeMax = 24;
        return label;
    }


    // 기존 상점 색에 맞춘 테스트 버튼 생성
    private Button CreatePrototypeButton(Transform parent, string objectName, string caption, float left, float bottom, float right, float top)
    {
        // 버튼 클릭과 키보드 선택에 같은 배경 이미지 사용
        RectTransform rect = CreatePrototypeRect(parent, objectName, left, bottom, right, top);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = Mint;
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        CreatePrototypeText(rect, "Label", 0.03f, 0, 0.97f, 1).text = caption;
        return button;
    }
}
#endif
