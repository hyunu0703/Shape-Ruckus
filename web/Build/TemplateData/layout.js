const unityCanvas = document.querySelector("#unity-canvas");
const designWidth = unityCanvas.width;
const designHeight = unityCanvas.height;
document.documentElement.style.setProperty("--game-width", designWidth + "px");
document.documentElement.style.setProperty("--game-ratio", designWidth / designHeight);

const isMobile = navigator.userAgentData?.mobile === true ||
    /Android|iPhone|iPad|iPod/i.test(navigator.userAgent) ||
    (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
document.documentElement.classList.toggle("unity-mobile", isMobile);

async function lockLandscape() {
    try {
        await screen.orientation?.lock?.("landscape");
    } catch {
        // 일반 탭에서 회전 잠금이 차단되면 전체화면 진입 때 다시 요청한다.
    }
}

const landscapeButton = document.querySelector("#unity-landscape-button");
const fullscreenButton = document.querySelector("#unity-fullscreen-button");
if (document.fullscreenEnabled) {
    fullscreenButton.hidden = false;
    landscapeButton.hidden = !(isMobile && typeof screen.orientation?.lock === "function");
}

async function enterFullscreen() {
    try {
        await document.documentElement.requestFullscreen();
        if (isMobile) await lockLandscape();
    } catch {
        // 전체화면이 거부되어도 현재 브라우저 창에서 플레이할 수 있다.
        landscapeButton.hidden = true;
    }
}

fullscreenButton.addEventListener("click", enterFullscreen);
landscapeButton.addEventListener("click", enterFullscreen);
if (isMobile) lockLandscape();
