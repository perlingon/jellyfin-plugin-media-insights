/* Media Insights: shows the critics' consensus, mood, heads-up, awards and
   trivia on film and series detail pages in the Jellyfin web client. */
(function () {
    'use strict';
    var cache = {};
    var configPromise = null;

    function log() {
        var a = Array.prototype.slice.call(arguments);
        a.unshift('[MediaInsights]');
        console.info.apply(console, a);
    }
    log('script loaded');

    // Works with or without the legacy global ApiClient.
    function token() {
        try {
            if (window.ApiClient && window.ApiClient.accessToken && window.ApiClient.accessToken()) return window.ApiClient.accessToken();
        } catch (e) { }
        try {
            var creds = JSON.parse(localStorage.getItem('jellyfin_credentials') || '{}');
            var servers = (creds.Servers || []).filter(function (s) { return s.AccessToken; });
            if (servers.length) return servers[0].AccessToken;
        } catch (e) { }
        return null;
    }

    function url(path) {
        var i = location.pathname.indexOf('/web/');
        var base = i >= 0 ? location.pathname.substring(0, i) : '';
        return location.origin + base + '/' + path;
    }

    function config() {
        if (!configPromise) {
            configPromise = fetch(url('MediaInsights/web/config'), { headers: auth() })
                .then(function (r) { return r.ok ? r.json() : { showInWebUi: false, status: r.status }; })
                .catch(function (e) { return { showInWebUi: false, error: String(e) }; })
                .then(function (c) { log('config', c); if (c.status === 401) configPromise = null; return c; });
        }
        return configPromise;
    }

    function auth() {
        return { Authorization: 'MediaBrowser Token="' + token() + '"' };
    }

    function itemId() {
        var m = /[?&]id=([0-9a-fA-F-]{32,36})/.exec(location.hash || location.search);
        return m ? m[1] : null;
    }

    function esc(s) {
        var d = document.createElement('div');
        d.textContent = s;
        return d.innerHTML;
    }

    function render(data) {
        var parts = [];
        if (data.label) parts.push('<div class="mi-label">' + esc(data.label) + '</div>');
        if (data.consensus) parts.push('<p class="mi-consensus">' + esc(data.consensus) + '</p>');
        if (data.mood) parts.push('<p class="mi-line"><b>Mood:</b> ' + esc(data.mood) + '</p>');
        if (data.headsup) parts.push('<p class="mi-line"><b>Heads-up:</b> ' + esc(data.headsup) + '</p>');
        if (data.awards) parts.push('<p class="mi-line"><b>Awards:</b> ' + esc(data.awards) + '</p>');
        if (data.trivia && data.trivia.length) {
            parts.push('<h3 class="mi-sub">Trivia</h3><ul class="mi-trivia">' +
                data.trivia.map(function (t) { return '<li>' + esc(t) + '</li>'; }).join('') + '</ul>');
        }
        var source = 'AI summary';
        if (data.triviaSource && data.trivia && data.trivia.length) {
            source += ' \u00b7 Trivia: <a href="' + esc(data.triviaSource) + '" target="_blank" rel="noopener">Wikipedia</a> (CC BY-SA)';
        }
        parts.push('<p class="mi-source">' + source + '</p>');
        return '<h2 class="sectionTitle">Insights</h2>' + parts.join('');
    }

    var style = document.createElement('style');
    style.textContent =
        '.mediaInsights{margin:1.5em 0;max-width:60em}' +
        '.mediaInsights .mi-label{display:inline-block;font-size:.8em;text-transform:uppercase;letter-spacing:.05em;opacity:.8;border:1px solid currentColor;border-radius:4px;padding:.1em .5em;margin-bottom:.5em}' +
        '.mediaInsights .mi-consensus{font-size:1.05em;line-height:1.5}' +
        '.mediaInsights .mi-line{margin:.3em 0}' +
        '.mediaInsights .mi-sub{font-size:1em;margin:1em 0 .3em}' +
        '.mediaInsights .mi-trivia{margin:0;padding-left:1.2em}.mediaInsights .mi-trivia li{margin:.3em 0}' +
        '.mediaInsights .mi-source{font-size:.8em;opacity:.6;margin-top:.8em}';
    document.head.appendChild(style);

    function place(page, block) {
        var overview = page.querySelector('.overview');
        var anchor = overview ? (overview.closest('.detailSection, .overview-container') || overview) : null;
        if (anchor && anchor.parentNode) {
            anchor.parentNode.insertBefore(block, anchor.nextSibling);
            return true;
        }
        var content = page.querySelector('.detailPageContent, .detailPagePrimaryContent');
        if (content) {
            content.insertBefore(block, content.firstChild);
            return true;
        }
        page.appendChild(block);
        return false;
    }

    function update() {
        var id = itemId();
        var page = document.querySelector('.itemDetailPage:not(.hide)') || document.querySelector('#itemDetailPage:not(.hide)');
        if (!id || !page || !token()) return;
        var existing = page.querySelector('.mediaInsights');
        if (existing && existing.getAttribute('data-id') === id) return;
        if (existing) existing.remove();

        config().then(function (cfg) {
            if (!cfg.showInWebUi) return;
            var p = cache[id] || (cache[id] = fetch(url('MediaInsights/Items/' + id), { headers: auth() })
                .then(function (r) { log('item', id, r.status); return r.ok ? r.json() : null; })
                .catch(function (e) { log('item', id, String(e)); return null; }));
            p.then(function (data) {
                if (!data || data.skip || itemId() !== id || page.querySelector('.mediaInsights')) return;
                var block = document.createElement('div');
                block.className = 'mediaInsights detailSection';
                block.setAttribute('data-id', id);
                block.innerHTML = render(data);
                log('shown', id, place(page, block) ? 'after overview' : 'not placed');
            });
        });
    }

    document.addEventListener('viewshow', function () { setTimeout(update, 300); });
    window.addEventListener('hashchange', function () { setTimeout(update, 300); });
    new MutationObserver(function () { update(); }).observe(document.body, { childList: true, subtree: true });
    setTimeout(update, 500);
})();
