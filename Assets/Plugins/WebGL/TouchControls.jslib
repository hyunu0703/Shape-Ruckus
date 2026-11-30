mergeInto(LibraryManager.library, {
    SRUsesTouchControls: function () {
        return document.documentElement.classList.contains("unity-mobile") ? 1 : 0;
    },
    SRShowsLandscapeGame: function () {
        return !document.hidden && window.matchMedia("(orientation: landscape)").matches ? 1 : 0;
    }
});
