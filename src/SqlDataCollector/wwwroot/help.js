// Help page language: remembered per browser; first visit follows the browser language (Turkish -> "tr", otherwise "en").
window.sdcHelp = {
    getLanguage: function () {
        try {
            var saved = localStorage.getItem('sdc-help-lang');
            if (saved === 'tr' || saved === 'en') return saved;
        } catch (e) { /* storage blocked */ }
        var nav = (navigator.languages && navigator.languages[0]) || navigator.language || '';
        return nav.toLowerCase().indexOf('tr') === 0 ? 'tr' : 'en';
    },
    setLanguage: function (lang) {
        try { localStorage.setItem('sdc-help-lang', lang); } catch (e) { /* storage blocked */ }
    },
    // the topic in the address (#topic) exists in both languages: scroll to it after opening the page and after switching.
    // The page moves once more while it opens (Blazor focuses the title, pictures get their height): keep the place until
    // it is quiet or the reader does something. "instant": a smooth way over the whole page would be interrupted by that.
    scrollToHash: function () {
        if (!location.hash) return;
        var el = document.getElementById(decodeURIComponent(location.hash.substring(1)));
        if (!el) return;
        var go = function () { el.scrollIntoView({ behavior: 'instant' }); };
        var input = ['wheel', 'touchstart', 'pointerdown', 'keydown'];
        var stop = function () {
            window.removeEventListener('scroll', go);
            input.forEach(function (e) { window.removeEventListener(e, stop); });
        };
        window.addEventListener('scroll', go);
        input.forEach(function (e) { window.addEventListener(e, stop, { passive: true }); });
        setTimeout(stop, 1500);
        go();
    }
};
