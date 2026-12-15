using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 상점 카드의 가격 및 보유 상태 표시와 캐릭터 및 표정 구매
/// </summary>
public sealed partial class MainMenuShop
{
    /// <summary>
    /// 카드 하나의 구매 버튼과 재화 아이콘 및 가격 문구 연결
    /// </summary>
    [Serializable]
    private sealed class PriceTag
    {
        // 씬에 배치된 구매 버튼 표시 참조
        [SerializeField] private Button button;
        [SerializeField] private GameObject icon;
        [SerializeField] private TMP_Text label;

        public Button Button => this.button;
        public bool IsValid => this.button != null && this.icon != null && this.label != null;


        // 미보유 상품의 가격 또는 보유 문구 표시
        public void Show(int price, bool isOwned, bool canPurchase)
        {
            // 보유 상품의 아이콘을 숨기고 추가 구매 입력 차단
            this.icon.SetActive(!isOwned);
            this.label.text = isOwned ? OwnedText : price.ToString();
            this.button.interactable = !isOwned && canPurchase;
        }
    }

    // 서버 shop-items.js의 실제 차감액과 함께 변경할 표시 가격
    private const int CharacterGemPrice = 200;
    private const int ExpressionCoinPrice = 100;
    private const string OwnedText = "보유 중";

    // 카드 순서에 맞춘 구매 버튼과 중앙 안내 문구
    [SerializeField] private PriceTag[] characterPrices;
    [SerializeField] private PriceTag[] expressionPrices;
    [SerializeField] private TMP_Text purchaseStatus;

    // 진열 순서별 도감 번호와 현재 구매 요청 상태
    private int[] characterCatalogIndices;
#if UNITY_EDITOR || UNITY_WEBGL
    private bool isPurchasing;
#endif


    // 구매 버튼 참조와 진열 캐릭터의 도감 번호 확인
    private bool PreparePurchases()
    {
        // 카드 개수만큼 연결된 버튼과 문구 검사
        if (this.purchaseStatus == null ||
            !HasPrices(this.characterPrices, this.characters.Length) ||
            !HasPrices(this.expressionPrices, this.catalog.ExpressionCount))
        {
            return false;
        }

        // 상점과 도감의 서로 다른 캐릭터 순서를 같은 이미지로 연결
        this.characterCatalogIndices = Array.ConvertAll(this.characters, this.catalog.FindShapeIndex);
        return !Array.Exists(this.characterCatalogIndices, index => index < 0);
    }


    // 상품 개수만큼 가격 표시가 연결되었는지 확인
    private static bool HasPrices(PriceTag[] prices, int count)
    {
        return prices != null && prices.Length == count && !Array.Exists(prices, price => price == null || !price.IsValid);
    }


    // 카드별 구매 입력 연결
    private void ConnectPurchases()
    {
#if UNITY_EDITOR || UNITY_WEBGL
        // 카드 배열 순서를 캐릭터와 표정 번호로 전달
        for (int index = 0; index < this.characterPrices.Length; index++)
        {
            int choice = index;
            this.characterPrices[index].Button.onClick.AddListener(() => Purchase(choice, false));
        }

        for (int index = 0; index < this.expressionPrices.Length; index++)
        {
            int choice = index;
            this.expressionPrices[index].Button.onClick.AddListener(() => Purchase(choice, true));
        }
#endif
    }


    // 현재 계정의 보유 상태를 모든 카드에 반영
    private void RenderPurchases()
    {
        // 지급 서버와 연결되지 않는 PC 실행판에서는 가격만 표시
#if UNITY_EDITOR || UNITY_WEBGL
        bool canPurchase = !this.isPurchasing;

        // 인증 세션이 한 번에 요청 하나만 처리하므로 다른 지급 입력도 함께 제한
        if (this.rewardedAdButton != null && this.dummyPurchaseButton != null)
        {
            this.rewardedAdButton.interactable = canPurchase;
            this.dummyPurchaseButton.interactable = canPurchase;
        }
#else
        const bool canPurchase = false;
#endif

        for (int index = 0; index < this.characterPrices.Length; index++)
        {
            bool isOwned = this.catalog.IsCharacterOwned(this.characterCatalogIndices[index]);
            this.characterPrices[index].Show(CharacterGemPrice, isOwned, canPurchase);
        }

        for (int index = 0; index < this.expressionPrices.Length; index++)
        {
            this.expressionPrices[index].Show(ExpressionCoinPrice, this.catalog.IsExpressionOwned(index), canPurchase);
        }
    }


#if UNITY_EDITOR || UNITY_WEBGL
    // 누른 상품의 재화 차감과 보유 등록 요청
    private async void Purchase(int index, bool isExpression)
    {
        // 중복 요청 차단 및 구매할 상품을 미리보기에 표시
        if (this.isPurchasing)
        {
            return;
        }

        SelectPreview(index, isExpression);
        StartAuthSession auth = this.session.Auth;

        // 지급 서버와 로그인 계정 확인
        if (!auth.SupportsPrototypeShop)
        {
            this.purchaseStatus.text = Application.isEditor ? "Firebase Emulator를 켜고 Start 씬부터 실행해 주세요." :
                "Shape Ruckus 배포 주소에서 구매할 수 있습니다.";
            return;
        }

        if (string.IsNullOrEmpty(auth.Uid))
        {
            this.purchaseStatus.text = GetPurchaseError("UNAUTHORIZED", isExpression);
            return;
        }

        // 확인된 잔액이 부족하면 요청 생략, 잔액 미확인 상태는 서버 판정 사용
        if (isExpression ? auth.Coins < ExpressionCoinPrice : auth.Gems < CharacterGemPrice)
        {
            this.purchaseStatus.text = GetPurchaseError("INSUFFICIENT_FUNDS", isExpression);
            return;
        }

        // 서버 저장 완료 전까지 모든 구매 입력 차단
        this.isPurchasing = true;
        this.purchaseStatus.text = "구매 중…";
        RenderPurchases();
        string itemId = isExpression ? this.catalog.GetExpressionItemId(index) :
            this.catalog.GetCharacterItemId(this.characterCatalogIndices[index]);
        string result;

        try
        {
            await auth.PurchaseItemAsync(itemId);
            result = "구매를 완료했습니다.";
        }
        catch (Exception exception)
        {
            // 응답 유실 후 다시 눌러도 서버가 보유 상품의 중복 차감 방지
            Debug.LogWarning("상품 구매 확인 실패 · " + exception.Message);
            result = GetPurchaseError(exception.Message, isExpression);
        }

        this.isPurchasing = false;

        // 요청 중 씬이 종료된 경우 제거된 UI 접근 방지
        if (this != null)
        {
            this.purchaseStatus.text = result;
            this.session.NotifyChanged();
        }
    }


    // 구매 실패 코드를 중앙 안내 문구로 변환
    private static string GetPurchaseError(string code, bool isExpression)
    {
        return code switch
        {
            "INSUFFICIENT_FUNDS" => isExpression ? "골드가 부족합니다." : "다이아가 부족합니다.",
            "UNAUTHORIZED" or "CANCELLED" => "Start 씬에서 다시 로그인해 주세요.",
            "SHOP_DISABLED" => "상품 구매가 종료되었습니다.",
            _ => "구매를 확인하지 못했습니다. 다시 눌러 주세요."
        };
    }
#endif
}
