/* Media Insights: shows the critics' consensus, mood, heads-up, awards and
   trivia on film and series detail pages in the Jellyfin web client, and a
   series' renewal status line under its external links, and library connections
   (co-stars, directors, collections) on person pages. */
(function () {
    'use strict';
    var cache = {};
    var renewalCache = {};
    var connectionsCache = {};
    var titlesCache = {};
    var configPromise = null;
    var RECHECK_MS = 5 * 60 * 1000;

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
        '.mi-renewal{margin:.7em 0;font-weight:500}.mi-renewalSection .mi-source{margin:-.4em 0 .7em}' +
        '.mi-connections{padding:1em 0}.mi-connections .mi-row{margin:0 0 3.2em}.mi-connections .sectionTitle{margin-bottom:.5em}' +
        '.mi-chips{display:flex;flex-wrap:wrap;gap:.8em;font-size:1.3em}' +
        '.mi-chip{display:flex;align-items:center;gap:.7em;background:rgba(255,255,255,.08);border:0;border-radius:2.2em;padding:.45em 1.3em .45em .45em;color:inherit;font:inherit;text-align:left;cursor:pointer}' +
        '.mi-chip:hover,.mi-chip:focus,.mi-chip.mi-open{background:rgba(255,255,255,.18);outline:0}' +
        '.mi-chip.mi-coll{border-radius:.5em;padding:.45em 1.3em}' +
        '.mi-avs{display:flex}.mi-av{width:2.6em;height:2.6em;border-radius:50%;flex:none;display:flex;align-items:center;justify-content:center;font-size:.8em;font-weight:600;color:#fff;background-size:cover;background-position:center;box-shadow:0 0 0 2px rgba(0,0,0,.6)}' +
        '.mi-avs .mi-av+.mi-av{margin-left:-.7em}.mi-av{position:relative;overflow:hidden}.mi-av img{position:absolute;inset:0;width:100%;height:100%;object-fit:cover}' +
        '.mi-chip .mi-name{display:block;font-size:.95em}.mi-chip .mi-count{display:block;font-size:.78em;opacity:.65}' +
        '.mi-detail{margin:.9em 0 0 .2em;font-size:1.2em;line-height:1.7}.mi-detail a{color:inherit;text-decoration:none;border-bottom:1px dotted currentColor}.mi-detail .mi-sep{opacity:.5;margin:0 .4em}';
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
        if (!renewalCache[id] || Date.now() - renewalCache[id].t > RECHECK_MS) {
            renewalCache[id] = fetch(url('MediaInsights/Items/' + id + '/Renewal?language=' + encodeURIComponent(wantedLanguage())), { headers: auth(), cache: 'no-cache' })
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
            renewalCache[id].t = Date.now();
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

    // --- Library connections on person pages -------------------------------------------------
    // Rows of chips ("Often acts with", "Directed by", "Often directs", "Keeps coming back in");
    // clicking a chip shows a line with links to the people, the collection and the shared films.

    function serverIdParam() {
        var m = /[?&]serverId=([0-9a-fA-F-]+)/.exec(location.hash || location.search);
        return m ? '&serverId=' + m[1] : '';
    }

    function link(id, text) {
        return id ? '<a href="#/details?id=' + esc(String(id)) + serverIdParam() + '">' + esc(text) + '</a>' : esc(text);
    }

    function initials(name) {
        return String(name || '').split(/\s+/).filter(Boolean).map(function (w) { return w.charAt(0); }).filter(function (c) { return /\p{L}/u.test(c); })
            .slice(0, 2).join('').toUpperCase();
    }

    function avatar(person) {
        var hue = 0;
        for (var i = 0; i < person.name.length; i++) hue = (hue * 31 + person.name.charCodeAt(i)) % 360;
        var bg = 'hsl(' + hue + ',22%,38%)';
        // Initials underneath; the photo covers them, and is removed when the person has none.
        var img = person.id ? '<img alt="" loading="lazy" src="' + esc(url('Items/' + person.id + '/Images/Primary?fillHeight=80&fillWidth=80&quality=90')) + '" onerror="this.remove()">' : '';
        return '<span class="mi-av" style="background-color:' + bg + '">' + esc(initials(person.name)) + img + '</span>';
    }

    function fill(template, a, b) {
        return String(template).replace('{0}', a).replace('{1}', b);
    }

    // A group's title by its kind; the plugin gives the facts, the words are here (English-neutral).
    function groupName(g) {
        var t = g.title || {};
        if (t.kind === 'series' && t.name) return t.name;
        if (t.kind === 'directors' && t.name) return t.name;
        if (t.kind === 'members' && t.surnames && t.surnames.length) {
            return t.surnames.length < 3 ? t.surnames.join(' & ') : t.surnames.slice(0, -1).join(', ') + ' & ' + t.surnames[t.surnames.length - 1];
        }
        // Other groups (a director's regulars, or named after their films): the first surnames.
        var last = function (n) { var w = String(n).trim().split(/\s+/); return w[w.length - 1]; };
        return g.members.slice(0, 3).map(function (m) { return last(m.name); }).join(', ') + (g.members.length > 3 ? ' \u2026' : '');
    }

    function personChips(groups, T) {
        return groups.map(function (g) {
            var shown = g.members.slice(0, 3);
            var avs = shown.map(avatar).join('') + (g.members.length > 3 ? '<span class="mi-av" style="background:rgba(255,255,255,.25)">+' + (g.members.length - 3) + '</span>' : '');
            var name = g.members.length === 1 ? g.members[0].name : groupName(g);
            return { html: '<span class="mi-avs">' + avs + '</span><span><span class="mi-name">' + esc(name) + '</span><span class="mi-count">' + esc(fill(T.filmCount, g.filmsTogether)) + '</span></span>',
                people: g.members, collection: g.title && g.title.kind === 'series' && g.title.id ? { id: g.title.id, name: g.title.name } : null, items: g.items, cls: '' };
        });
    }

    function themeChips(themes, T) {
        return themes.map(function (t) {
            return { html: '<span><span class="mi-name">' + esc(t.name) + '</span><span class="mi-count">' + esc(fill(T.filmsOfCollection, t.films, t.collectionSize)) + '</span></span>',
                people: [], collection: { id: t.id, name: t.name }, items: t.items, cls: ' mi-coll' };
        });
    }

    function userId() {
        try { if (window.ApiClient && window.ApiClient.getCurrentUserId && window.ApiClient.getCurrentUserId()) return window.ApiClient.getCurrentUserId(); } catch (e) { }
        try {
            var creds = JSON.parse(localStorage.getItem('jellyfin_credentials') || '{}');
            var s = (creds.Servers || []).filter(function (x) { return x.AccessToken && x.UserId; });
            if (s.length) return s[0].UserId;
        } catch (e) { }
        return null;
    }

    // Names and years of the shared films (only fetched when a chip is opened).
    function titles(ids) {
        var missing = ids.filter(function (i) { return !titlesCache[i]; });
        if (!missing.length) return Promise.resolve(ids.map(function (i) { return titlesCache[i]; }));
        var uid = userId();
        var path = (uid ? 'Users/' + uid + '/Items' : 'Items') + '?Ids=' + missing.join(',') + '&Fields=ProductionYear';
        return fetch(url(path), { headers: auth() })
            .then(function (r) { return r.ok ? r.json() : { Items: [] }; })
            .catch(function () { return { Items: [] }; })
            .then(function (data) {
                (data.Items || []).forEach(function (it) { titlesCache[String(it.Id).replace(/-/g, '')] = { id: it.Id, name: it.Name + (it.ProductionYear ? ' (' + it.ProductionYear + ')' : '') }; });
                return ids.map(function (i) { return titlesCache[String(i).replace(/-/g, '')]; }).filter(Boolean);
            });
    }

    function renderConnections(data) {
        var u = data.uiText || {};
        var T = {
            oftenActsWith: u.oftenActsWith || 'Often acts with', directedBy: u.directedBy || 'Directed by', directsOften: u.directsOften || 'Often directs',
            keepsComingBack: u.keepsComingBack || 'Keeps coming back in', filmCount: u.filmCount || '{0} films', filmsOfCollection: u.filmsOfCollection || '{0} of {1} films'
        };
        var single = function (list) { return (list || []).map(function (p) { return { members: [p], filmsTogether: p.filmsTogether, items: p.items || [] }; }); };
        var rows = [
            [T.oftenActsWith, personChips(data.coStarGroups && data.coStarGroups.length ? data.coStarGroups : single(data.frequentCoStars), T)],
            [T.directsOften, personChips(data.directedGroups && data.directedGroups.length ? data.directedGroups : single(data.frequentlyDirected), T)],
            [T.directedBy, personChips(data.directorGroups && data.directorGroups.length ? data.directorGroups : single(data.directedBy), T)],
            [T.keepsComingBack, themeChips((data.themes || []).concat((data.directedThemes || []).filter(function (d) { return !(data.themes || []).some(function (t) { return t.id === d.id; }); })).slice(0, 4), T)]
        ].filter(function (r) { return r[1].length; });
        var chips = [];
        var html = rows.map(function (r, n) {
            return '<div class="mi-row"><h2 class="sectionTitle">' + esc(r[0]) + '</h2><div class="mi-chips">' + r[1].map(function (c) {
                chips.push(c);
                return '<button type="button" class="mi-chip' + c.cls + '" data-chip="' + (chips.length - 1) + '">' + c.html + '</button>';
            }).join('') + '</div><div class="mi-detail" hidden></div></div>';
        }).join('');
        return { html: html, chips: chips };
    }

    function updateConnections(page, id) {
        var existing = page.querySelector('.mi-connections');
        if (existing && existing.getAttribute('data-id') === id) return;
        if (existing) existing.remove();
        if (!connectionsCache[id]) {
            connectionsCache[id] = fetch(url('MediaInsights/Persons/' + id + '/Connections?language=' + encodeURIComponent(wantedLanguage())), { headers: auth() })
                // 404: not a person, unknown, or library connections turned off.
                .then(function (r) { if (r.status !== 404) log('connections', id, r.status); return r.ok ? r.json() : null; })
                .catch(function (e) { log('connections', id, String(e)); return null; });
        }
        connectionsCache[id].then(function (data) {
            if (!data || itemId() !== id || page.querySelector('.mi-connections')) return;
            var built = renderConnections(data);
            if (!built.chips.length) return;
            var block = document.createElement('div');
            block.className = 'mi-connections verticalSection';
            block.setAttribute('data-id', id);
            block.innerHTML = built.html;
            block.addEventListener('click', function (e) {
                var button = e.target.closest && e.target.closest('.mi-chip');
                if (!button) return;
                e.preventDefault();
                var row = button.closest('.mi-row');
                var detail = row.querySelector('.mi-detail');
                var open = button.classList.contains('mi-open');
                block.querySelectorAll('.mi-chip.mi-open').forEach(function (b) { b.classList.remove('mi-open'); });
                block.querySelectorAll('.mi-detail').forEach(function (d) { d.hidden = true; d.innerHTML = ''; });
                if (open) return;
                button.classList.add('mi-open');
                var chip = built.chips[+button.getAttribute('data-chip')];
                var head = [];
                if (chip.collection) head.push(link(chip.collection.id, chip.collection.name));
                chip.people.forEach(function (p) { head.push(link(p.id, p.name)); });
                detail.hidden = false;
                detail.innerHTML = head.join(', ');
                titles(chip.items).then(function (films) {
                    if (!button.classList.contains('mi-open')) return;
                    detail.innerHTML = head.join(', ') + (films.length ? '<span class="mi-sep">\u2014</span>' + films.map(function (f) { return link(f.id, f.name); }).join('<span class="mi-sep">\u00b7</span>') : '');
                });
            });
            log('connections shown', id, place(page, block) ? 'after overview' : 'not placed');
        });
    }

    function update() {
        var id = itemId();
        var page = document.querySelector('.itemDetailPage:not(.hide)') || document.querySelector('#itemDetailPage:not(.hide)');
        if (!id || !page || !token()) return;
        config().then(function (cfg) { if (cfg.showInWebUi && (!cfg.show || cfg.show.renewal !== false)) updateRenewal(page, id); });
        config().then(function (cfg) { if (cfg.showInWebUi && cfg.show && cfg.show.connections) updateConnections(page, id); });
        var existing = page.querySelector('.mediaInsights');
        // The same page shown again keeps its block until the texts are due a new check.
        if (existing && existing.getAttribute('data-id') === id && cache[id] && Date.now() - cache[id].t <= RECHECK_MS) return;

        config().then(function (cfg) {
            if (!cfg.showInWebUi) return;
            // Asked again after a few minutes (the browser revalidates with the ETag, so an
            // unchanged answer costs a 304), so new or rewritten texts show without a reload.
            var hit = cache[id];
            if (!hit || Date.now() - hit.t > RECHECK_MS) {
                hit = cache[id] = { t: Date.now(), p: fetch(url('MediaInsights/Items/' + id + '?language=' + encodeURIComponent(wantedLanguage())), { headers: auth(), cache: 'no-cache' })
                    .then(function (r) { log('item', id, r.status); return r.ok ? r.json() : null; })
                    .catch(function (e) { log('item', id, String(e)); return null; }) };
            }
            var p = hit.p;
            p.then(function (data) {
                if (itemId() !== id) return;
                var shown = page.querySelector('.mediaInsights');
                if (shown && shown.getAttribute('data-id') === id && shown.getAttribute('data-checked') === String(hit.t)) return;
                var html = data && !(data.skip && data.skip !== 'negative' && data.skip !== 'unknown') ? render(data, cfg.show, cfg.awardsPlacement || 'trivia') : '';
                if (shown && (shown.getAttribute('data-id') !== id || shown.getAttribute('data-html') !== html)) { shown.remove(); shown = null; }
                if (shown) { shown.setAttribute('data-checked', String(hit.t)); return; }
                if (!html) return;
                var block = document.createElement('div');
                block.className = 'mediaInsights detailSection';
                block.setAttribute('data-id', id);
                block.setAttribute('data-checked', String(hit.t));
                block.setAttribute('data-html', html);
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
