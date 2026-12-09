/* Media Insights: shows the critics' consensus, mood, heads-up, awards and
   trivia on film and series detail pages in the Jellyfin web client, and a
   series' renewal status line under its external links. */
(function () {
    'use strict';
    var cache = {};
    var renewalCache = {};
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
    // Headings and small words come from the server in the texts' language (written once per
    // language the server uses); English when an older plugin version answers without them.
    function uiText(data) {
        var u = data.uiText || {};
        return {
            take: u.quickTake || 'Consensus',
            prefix: u.headlineFormat === 'prefix',
            trivia: data.triviaLabel || 'Trivia',
            more: u.more || 'More',
            heads: (data.headsupLabel || 'Heads-up') + ':',
            awards: (data.awardsLabel || 'Awards') + ':',
            ai: u.aiSummary || 'AI summary',
            source: u.source || 'Source'
        };
    }

    function wantedLanguage() {
        return document.documentElement.getAttribute('lang') || navigator.language || '';
    }

    // parts: which parts the settings show (missing from an older plugin answer: all).
    // awardsIn: "line" (own line after the heads-up) or "trivia" (last trivia item; older plugins).
    function render(data, parts, awardsIn) {
        var on = function (k) { return !parts || parts[k] !== false; };
        var T = uiText(data);
        var insights = [];
        var labels = [].concat(data.labels || [], (data.consensusLabel || data.label) ? String(data.consensusLabel || data.label).split(',') : [])
            .map(function (l) { return String(l).trim(); }).filter(Boolean);
        // A headline such as "A cult classic" replaces the heading, or follows it ("Consensus – A cult classic").
        if (!on('consensus')) labels = [];
        var heading = labels.length
            ? '<h2 class="sectionTitle mi-labelTitle">' + (T.prefix ? esc(T.take) + ' \u2013 ' : '') + labels.map(function (l) { return esc(l.charAt(0).toUpperCase() + l.slice(1)); }).join(' \u00b7 ') + '</h2>'
            : '<h2 class="sectionTitle">' + esc(T.take) + '</h2>';
        if (data.mood && on('mood')) insights.push('<p class="mi-line tagline">' + esc(data.mood.charAt(0).toUpperCase() + data.mood.slice(1)) + '</p>');
        if (!on('consensus')) {
            // turned off in the settings
        } else if (data.consensusShort && data.consensus) {
            insights.push('<p class="mi-consensus mi-consensusShort">' + esc(data.consensusShort) +
                ' <button type="button" class="button-link mi-more">' + esc(T.more) + '</button></p>' +
                '<p class="mi-consensus mi-consensusLong" hidden>' + esc(data.consensus) + '</p>');
        } else if (data.consensus || data.consensusShort) {
            insights.push('<p class="mi-consensus">' + esc(data.consensus || data.consensusShort) + '</p>');
        }
        if (data.headsup && on('headsup')) insights.push('<p class="mi-line"><b>' + esc(T.heads) + '</b> ' + esc(data.headsup) + '</p>');
        var awardsLine = awardsIn === 'line';
        if (data.awards && on('awards') && awardsLine) insights.push('<p class="mi-line mi-awards"><b>' + esc(T.awards) + '</b> ' + esc(data.awards) + '</p>');

        var items = (on('trivia') ? data.trivia || [] : []).map(function (t) { return '<li>' + esc(t) + '</li>'; });
        if (data.awards && on('awards') && !awardsLine) items.push('<li class="mi-awards">' + esc(data.awards) + '</li>');
        var hasTrivia = items.length > 0;
        var triviaSource = data.triviaSource && data.trivia && data.trivia.length && on('trivia')
            ? esc(T.source) + ': <a href="' + esc(data.triviaSource) + '" target="_blank" rel="noopener">Wikipedia</a> (CC BY-SA)'
            : esc(T.ai);

        var html = '';
        if (insights.length) {
            html += '<div class="detailSectionContent mi-insights">' + heading + insights.join('') +
                '<p class="mi-source">' + esc(T.ai) + '</p></div>';
        }
        if (hasTrivia) {
            html += '<div class="detailSectionContent mi-triviaSection"><h2 class="sectionTitle">' + esc(T.trivia) + '</h2><ul class="mi-trivia">' +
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
        '.mediaInsights .mi-more{background:none;border:0;padding:0;font:inherit;color:inherit;text-decoration:underline;cursor:pointer}' +
        '.mediaInsights .mi-consensus{font-size:1.05em;line-height:1.5}' +
        '.mediaInsights .mi-line{margin:.3em 0}' +
        '.mediaInsights .mi-trivia{margin:0;padding-left:1.2em}.mediaInsights .mi-trivia li{margin:.3em 0}' +
        '.mediaInsights .mi-source,.mi-renewalSection .mi-source{font-size:.8em;opacity:.6;margin-top:.8em}' +
        '.mi-renewal{margin:.7em 0;font-weight:500}.mi-renewalSection .mi-source{margin:-.4em 0 .7em}';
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

    // The renewal line ("Season 4 confirmed · Premieres 4 Mar 2027") goes after the external
    // links, right before .itemDetailsGroup. Only series (and their seasons and episodes) have one.
    function updateRenewal(page, id) {
        var existing = page.querySelector('.mi-renewalSection');
        if (existing && existing.getAttribute('data-id') === id) return;
        if (existing) existing.remove();
        if (!renewalCache[id]) {
            renewalCache[id] = fetch(url('MediaInsights/Items/' + id + '/Renewal?language=' + encodeURIComponent(wantedLanguage())), { headers: auth() })
                .then(function (r) {
                    // 204: no status (not a series, or not checked or active); 404: unknown item.
                    log('renewal', id, r.status);
                    return r.status === 200 ? r.json() : null;
                })
                .then(function (status) {
                    if (status && !status.line) log('renewal', id, 'no line to show (state ' + status.state + ', hidden by the settings)');
                    return status;
                })
                .catch(function (e) { log('renewal', id, String(e)); return null; });
        }
        renewalCache[id].then(function (status) {
            if (!status || !status.line || itemId() !== id || page.querySelector('.mi-renewalSection')) return;
            var group = page.querySelector('.itemDetailsGroup');
            if (!group || !group.parentNode) { log('renewal', id, 'no .itemDetailsGroup on the page'); return; }
            // div.detailSectionContent.mi-renewalSection (min-height 0) > p.mi-renewal
            var section = document.createElement('div');
            section.className = 'detailSectionContent mi-renewalSection';
            section.style.minHeight = '0';
            section.setAttribute('data-id', id);
            var line = document.createElement('p');
            line.className = 'mi-renewal';
            if (status.lineLanguage) line.setAttribute('lang', status.lineLanguage);
            line.textContent = status.line;
            section.appendChild(line);
            // Where the result was found (the web page, or TMDB), as a small "Source: Publisher"
            // label styled like the other source labels; "Sources: TMDB, Publisher" when a web
            // search added details to TMDB's renewal.
            function link(url, name) {
                if (!/^https?:\/\//.test(url || '')) return null;
                if (!name) { try { name = new URL(url).hostname.replace(/^www\./, ''); } catch (e) { return null; } }
                var a = document.createElement('a');
                a.href = url;
                a.target = '_blank';
                a.rel = 'noopener';
                a.textContent = name;
                return a;
            }
            var links = [link(status.source, status.sourceName), link(status.detailsSource, status.detailsSourceName)].filter(Boolean);
            if (links.length) {
                var src = document.createElement('p');
                src.className = 'mi-source';
                if (status.lineLanguage) src.setAttribute('lang', status.lineLanguage);
                src.appendChild(document.createTextNode((links.length > 1 ? (status.sourcesLabel || 'Sources') : (status.sourceLabel || 'Source')) + ': '));
                links.forEach(function (a, n) {
                    if (n) src.appendChild(document.createTextNode(', '));
                    src.appendChild(a);
                });
                section.appendChild(src);
            }
            group.parentNode.insertBefore(section, group);
            log('renewal shown', id);
        });
    }

    function update() {
        var id = itemId();
        var page = document.querySelector('.itemDetailPage:not(.hide)') || document.querySelector('#itemDetailPage:not(.hide)');
        if (!id || !page || !token()) return;
        config().then(function (cfg) { if (cfg.showInWebUi && (!cfg.show || cfg.show.renewal !== false)) updateRenewal(page, id); });
        var existing = page.querySelector('.mediaInsights');
        if (existing && existing.getAttribute('data-id') === id) return;
        if (existing) existing.remove();

        config().then(function (cfg) {
            if (!cfg.showInWebUi) return;
            var p = cache[id] || (cache[id] = fetch(url('MediaInsights/Items/' + id + '?language=' + encodeURIComponent(wantedLanguage())), { headers: auth() })
                .then(function (r) { log('item', id, r.status); return r.ok ? r.json() : null; })
                .catch(function (e) { log('item', id, String(e)); return null; }));
            p.then(function (data) {
                if (!data || (data.skip && data.skip !== 'negative' && data.skip !== 'unknown') || itemId() !== id || page.querySelector('.mediaInsights')) return;
                var html = render(data, cfg.show, cfg.awardsPlacement || 'trivia');
                if (!html) return;
                var block = document.createElement('div');
                block.className = 'mediaInsights detailSection';
                block.setAttribute('data-id', id);
                block.innerHTML = html;
                block.addEventListener('click', function (e) {
                    var more = e.target.closest && e.target.closest('.mi-more');
                    if (!more) return;
                    e.preventDefault();
                    var shortText = block.querySelector('.mi-consensusShort');
                    var longText = block.querySelector('.mi-consensusLong');
                    if (shortText) shortText.hidden = true;
                    if (longText) longText.hidden = false;
                });
                log('shown', id, place(page, block) ? 'after overview' : 'not placed');
            });
        });
    }

    document.addEventListener('viewshow', function () { setTimeout(update, 300); });
    window.addEventListener('hashchange', function () { setTimeout(update, 300); });
    new MutationObserver(function () { update(); }).observe(document.body, { childList: true, subtree: true });
    setTimeout(update, 500);
})();
