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

    // Two sections, Insights and Trivia, each in its own div.detailSectionContent.
    function render(data) {
        var insights = [];
        var labels = [].concat(data.labels || [], data.label ? String(data.label).split(',') : [])
            .map(function (l) { return String(l).trim(); }).filter(Boolean);
        if (labels.length) {
            insights.push('<div class="mi-labels">' + labels.map(function (l) { return '<span class="mi-label">' + esc(l) + '</span>'; }).join('') + '</div>');
        }
        if (data.mood) insights.push('<p class="mi-line tagline">' + esc(data.mood) + '</p>');
        if (data.consensus) insights.push('<p class="mi-consensus">' + esc(data.consensus) + '</p>');
        if (data.headsup) insights.push('<p class="mi-line"><b>Heads-up:</b> ' + esc(data.headsup) + '</p>');

        var items = (data.trivia || []).map(function (t) { return '<li>' + esc(t) + '</li>'; });
        if (data.awards) items.push('<li class="mi-awards">' + esc(data.awards) + '</li>');
        var hasTrivia = items.length > 0;
        var triviaSource = data.triviaSource && data.trivia && data.trivia.length
            ? 'Source: <a href="' + esc(data.triviaSource) + '" target="_blank" rel="noopener">Wikipedia</a> (CC BY-SA)'
            : 'AI summary';

        var html = '';
        if (insights.length) {
            html += '<div class="detailSectionContent mi-insights"><h2 class="sectionTitle">Insights</h2>' + insights.join('') +
                '<p class="mi-source">AI summary</p></div>';
        }
        if (hasTrivia) {
            html += '<div class="detailSectionContent mi-triviaSection"><h2 class="sectionTitle">Trivia</h2><ul class="mi-trivia">' +
                items.join('') + '</ul>' +
                '<p class="mi-source">' + triviaSource + '</p></div>';
        }
        return html;
    }

    var style = document.createElement('style');
    style.textContent =
        '.mediaInsights.detailSection{margin:1.5em 0;align-items:start}' +
        '.mediaInsights .mi-insights{grid-column:1 / 3}' +
        '.mediaInsights .mi-triviaSection{grid-column:3 / 5}' +
        '.mediaInsights .mi-label{display:inline-block;vertical-align:top;margin:0 .5em .5em 0;background-color:var(--selectorBackgroundColor);border-radius:var(--smallerRadius);color:var(--textColor);padding:.125em .5em;text-transform:capitalize}' +
        '.mediaInsights .mi-consensus{font-size:1.05em;line-height:1.5}' +
        '.mediaInsights .mi-line{margin:.3em 0}' +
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
                var html = render(data);
                if (!html) return;
                var block = document.createElement('div');
                block.className = 'mediaInsights detailSection';
                block.setAttribute('data-id', id);
                block.innerHTML = html;
                log('shown', id, place(page, block) ? 'after overview' : 'not placed');
            });
        });
    }

    document.addEventListener('viewshow', function () { setTimeout(update, 300); });
    window.addEventListener('hashchange', function () { setTimeout(update, 300); });
    new MutationObserver(function () { update(); }).observe(document.body, { childList: true, subtree: true });
    setTimeout(update, 500);
})();
