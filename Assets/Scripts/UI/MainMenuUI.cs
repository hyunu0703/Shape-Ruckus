using System;
using System.Globalization;
using TMPro;
using UnityEngine;

/// <summary>
/// 현재 Firebase 계정의 닉네임과 재화 보유량을 메인 메뉴에 표시
/// </summary>
public sealed class MainMenuUI : MonoBehaviour
{
    // 계정 정보 라벨과 갱신에 사용할 기존 세션
    private const string MissingValue = "—";
    [SerializeField] private TMP_Text nicknameLabel;
    [SerializeField] private TMP_Text coinLabel;
    [SerializeField] private TMP_Text gemLabel;
    private SharedSession session;


    // 계정 정보 라벨의 필수 참조 확인
    private void Awake()
    {
        // 씬 구성 누락 시 계정 정보 표시 중단
        if (this.nicknameLabel == null || this.coinLabel == null || this.gemLabel == null)
        {
            Debug.LogError("MainMenuUI의 계정 정보 라벨 참조 누락", this);
            enabled = false;
        }
    }


    // 세션 초기화 이후 계정 정보 표시 연결과 재화 조회
    private async void Start()
    {
        // Start에서 넘어온 세션과 씬 직접 실행 시 생성된 세션을 같은 경로로 조회
        this.session = SharedSession.Instance;

        if (this.session == null || !this.session.enabled)
        {
            Debug.LogError("MainMenu 씬의 활성 SharedSession 누락", this);
            enabled = false;
            return;
        }

        Subscribe();

        // 미인증 상태로 씬을 직접 실행한 경우 재화 요청 생략
        SharedSession currentSession = this.session;
        StartAuthSession auth = currentSession.Auth;

        if (string.IsNullOrEmpty(auth.Uid))
        {
            return;
        }

        // 재화 조회 실패 시 기존 닉네임과 나머지 메뉴 입력 유지
        try
        {
            await auth.RefreshBalancesAsync();
        }
        catch (InvalidOperationException exception)
        {
            if (exception.Message != "CANCELLED")
            {
                Debug.LogWarning("Firebase 재화 조회 실패 · " + exception.Message);
            }
        }

        // 조회 중 메뉴가 재생성된 경우에도 현재 세션 구독자에게 값 전달
        if (currentSession != null)
        {
            currentSession.NotifyChanged();
        }
    }


    // 메뉴 재활성화 시 계정 정보 변경 구독 복원
    private void OnEnable()
    {
        // 최초 활성화 시 세션 연결은 Start에서 처리
        if (this.session != null)
        {
            Subscribe();
        }
    }


    // 메뉴 비활성화 시 계정 정보 변경 구독 해제
    private void OnDisable()
    {
        // 초기화 이후 연결된 세션의 구독만 해제
        if (this.session != null)
        {
            this.session.Changed -= RenderProfile;
        }
    }


    // 현재 세션을 구독하고 계정 정보 즉시 표시
    private void Subscribe()
    {
        // 씬 진입 전에 확정된 계정 정보도 첫 화면에 반영
        this.session.Changed += RenderProfile;
        RenderProfile();
    }


    // 인증 세션의 닉네임 및 재화 수량을 라벨에 반영
    private void RenderProfile()
    {
        // 조회 전이나 조회 실패로 잔액을 알 수 없는 경우 자리 표시
        StartAuthSession auth = this.session.Auth;
        this.nicknameLabel.text = this.session.HasNickname ? this.session.Nickname : MissingValue;
        this.coinLabel.text = auth.Coins?.ToString("N0", CultureInfo.InvariantCulture) ?? MissingValue;
        this.gemLabel.text = auth.Gems?.ToString("N0", CultureInfo.InvariantCulture) ?? MissingValue;
    }
}
