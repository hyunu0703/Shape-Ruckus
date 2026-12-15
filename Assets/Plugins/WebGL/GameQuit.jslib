mergeInto(LibraryManager.library, {
    SRQuitGame: function () {
        // 브라우저가 탭 닫기를 거부한 경우에 남을 종료 안내 표시
        var screen = document.createElement("div");
        screen.textContent = "게임이 종료되었습니다. 이 탭을 닫아 주세요.";
        screen.style.cssText = "position:fixed;inset:0;z-index:2147483647;display:flex;align-items:center;" +
            "justify-content:center;padding:24px;text-align:center;background:#172929;color:#fffdf2;font:600 20px sans-serif";
        document.body.appendChild(screen);

        // 전체 화면 요소에 안내가 가려지는 상황 방지
        if (document.fullscreenElement) {
            document.exitFullscreen().catch(function () {});
        }

        window.close();
    }
});
