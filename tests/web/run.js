// Checks the web script against a fake Jellyfin server: a trimmed detail page plus
// canned answers from the plugin's API. Run with: node tests/web/run.js
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const here = __dirname;
const script = fs.readFileSync(path.join(here, '../../src/Jellyfin.Plugin.MediaInsights/Web/insights.js'), 'utf8');
const page = fs.readFileSync(path.join(here, 'fake-details.html'), 'utf8')
    .replace('</body>', '<script src="../MediaInsights/web/insights.js"></script></body>');
const id = '0123456789abcdef0123456789abcdef';
let failures = 0;

function check(ok, what) {
    console.log((ok ? 'ok   ' : 'FAIL ') + what);
    if (!ok) failures++;
}

async function scenario(name, answers, test) {
    const browser = await chromium.launch();
    const ctx = await browser.newContext();
    const tab = await ctx.newPage();
    const seen = [];
    const errors = [];
    tab.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
    await tab.route('http://jellyfin.test/**', route => {
        const url = new URL(route.request().url());
        seen.push(url.pathname + url.search);
        if (url.pathname === '/web/index.html') return route.fulfill({ contentType: 'text/html', body: page });
        if (url.pathname === '/MediaInsights/web/insights.js') return route.fulfill({ contentType: 'application/javascript', body: script });
        for (const [prefix, answer] of Object.entries(answers)) {
            if (url.pathname.startsWith(prefix)) {
                // null: no content (204), like the plugin answers for an item without a status.
                return answer === null
                    ? route.fulfill({ status: 204, body: '' })
                    : route.fulfill({ contentType: 'application/json', body: JSON.stringify(answer) });
            }
        }
        return route.fulfill({ status: 404, body: '' });
    });
    await tab.addInitScript(() => localStorage.setItem('jellyfin_credentials', JSON.stringify({ Servers: [{ AccessToken: 'test-token' }] })));
    await tab.goto('http://jellyfin.test/web/index.html#/details?id=' + id);
    await tab.waitForTimeout(1500);
    await test(tab, seen, name, errors);
    await browser.close();
}

(async () => {
    const config = { showInWebUi: true, fileTransformation: true };
    const renewal = { state: 'renewed', season: 4, line: 'Season 4 confirmed · Premieres 4 Mar 2027', lineLanguage: 'en',
        sourceKind: 'web', source: 'https://www.example.com/news/season-4', sourceName: 'Example News' };
    const tmdbRenewal = { state: 'renewed', season: 5, line: 'Season 5 confirmed', lineLanguage: 'en',
        sourceKind: 'tmdb', source: 'https://www.themoviedb.org/tv/1', sourceName: 'TMDB' };
    const insights = { consensus: 'Long text.', consensusShort: 'Short text.', mood: 'tense', trivia: ['One fact.'], language: 'en' };

    await scenario('series with insights and a renewal line', {
        '/MediaInsights/web/config': config,
        ['/MediaInsights/Items/' + id + '/Renewal']: renewal,
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab, seen) => {
        const line = tab.locator('.mi-renewal');
        check(await line.count() === 1, 'renewal line shown once');
        check((await line.textContent()) === renewal.line, 'renewal line text');
        const label = tab.locator('.mi-renewalSection p.mi-source');
        check(await label.count() === 1 && (await label.textContent()) === 'Source: Example News', 'source label under the line, like the other source labels');
        const same = await tab.evaluate(() => {
            const a = getComputedStyle(document.querySelector('.mi-renewalSection .mi-source'));
            const b = document.querySelector('.mediaInsights .mi-source');
            if (!b) return true;
            const c = getComputedStyle(b);
            return a.fontSize === c.fontSize && a.opacity === c.opacity;
        });
        check(same, 'source label styled like the AI summary and Wikipedia labels');
        const link = tab.locator('.mi-renewalSection .mi-source a');
        check(await link.count() === 1 && (await link.getAttribute('href')) === renewal.source && (await link.getAttribute('target')) === '_blank', 'web source linked, opens in a new tab');
        const placed = await tab.evaluate(() => {
            const l = document.querySelector('.mi-renewal');
            const box = l && l.parentElement;
            const group = document.querySelector('.itemDetailsGroup');
            return !!box && box.matches('div.detailSectionContent.mi-renewalSection') && box.style.minHeight === '0px'
                && box.children[0] === l && box.nextElementSibling === group;
        });
        check(placed, 'renewal line in div.detailSectionContent (min-height 0) right before .itemDetailsGroup');
        check(await tab.locator('.mediaInsights').count() === 1, 'insights block shown');
        check(seen.some(s => s.startsWith('/MediaInsights/Items/' + id + '/Renewal?language=')), 'renewal asked in the page language');
    });

    await scenario('series with a renewal line but no insights', {
        '/MediaInsights/web/config': config,
        ['/MediaInsights/Items/' + id + '/Renewal']: renewal,
        ['/MediaInsights/Items/' + id]: null,
    }, async (tab) => {
        check(await tab.locator('.mi-renewal').count() === 1, 'renewal line shown without insights');
    });

    await scenario('TMDB result', {
        '/MediaInsights/web/config': config,
        ['/MediaInsights/Items/' + id + '/Renewal']: tmdbRenewal,
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab) => {
        check((await tab.locator('.mi-renewal').textContent()) === tmdbRenewal.line && (await tab.locator('.mi-renewalSection .mi-source').textContent()) === 'Source: TMDB'
            && (await tab.locator('.mi-renewalSection .mi-source a').getAttribute('href')) === tmdbRenewal.source, 'TMDB results show "Source: TMDB"');
    });

    await scenario('TMDB result with web details', {
        '/MediaInsights/web/config': config,
        ['/MediaInsights/Items/' + id + '/Renewal']: Object.assign({}, tmdbRenewal, { source: 'https://www.themoviedb.org/tv/1/season/5', detailsSource: 'https://trade.example/news/1', detailsSourceName: 'Trade', sourcesLabel: 'Sources' }),
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab) => {
        check((await tab.locator('.mi-renewalSection .mi-source').textContent()) === 'Sources: TMDB, Trade'
            && await tab.locator('.mi-renewalSection .mi-source a').count() === 2, 'web details add a second source');
    });

    await scenario('hidden status (no line)', {
        '/MediaInsights/web/config': config,
        ['/MediaInsights/Items/' + id + '/Renewal']: { state: 'notConfirmed', season: 9, lineLanguage: 'en' },
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab) => {
        check(await tab.locator('.mi-renewal').count() === 0, 'nothing shown when the status has no line');
    });

    await scenario('item without a renewal status (a film)', {
        '/MediaInsights/web/config': config,
        ['/MediaInsights/Items/' + id + '/Renewal']: null,
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab, seen, name, errors) => {
        check(await tab.locator('.mi-renewal').count() === 0 && await tab.locator('.mediaInsights').count() === 1, 'no renewal line, insights still shown');
        check(!errors.some(e => /Renewal|Failed to load/.test(e)), 'no console error for an item without a status: ' + errors.join(' | '));
    });

    await scenario('web UI turned off', {
        '/MediaInsights/web/config': { showInWebUi: false, fileTransformation: true },
        ['/MediaInsights/Items/' + id + '/Renewal']: renewal,
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab) => {
        check(await tab.locator('.mi-renewal, .mediaInsights').count() === 0, 'nothing shown when the web UI setting is off');
    });

    await scenario('parts turned off in the settings', {
        '/MediaInsights/web/config': { showInWebUi: true, fileTransformation: true, show: { mood: false, headsup: true, trivia: false, awards: true, renewal: false } },
        ['/MediaInsights/Items/' + id + '/Renewal']: renewal,
        ['/MediaInsights/Items/' + id]: Object.assign({}, insights, { awards: 'Won one award.' }),
    }, async (tab) => {
        check(await tab.locator('.mi-renewal').count() === 0, 'no renewal line when turned off');
        check(await tab.locator('.mediaInsights .tagline').count() === 0, 'no mood line when turned off');
        check(await tab.locator('.mi-trivia li').count() === 1 && await tab.locator('.mi-awards').count() === 1, 'awards kept, trivia items dropped');
        check(await tab.locator('.mi-consensus').count() > 0, 'consensus still shown');
    });

    const P = n => n.toString(16).padStart(32, '0');
    const connections = {
        person: { id: id, name: 'Example Lead' }, films: 6, shows: 0,
        directedBy: [{ id: P(21), name: 'Dir One', filmsTogether: 3, libraryCount: 7, items: [P(1), P(2), P(3)] }],
        directorGroups: [{ members: [{ id: P(21), name: 'Dir One', libraryCount: 7 }], filmsTogether: 3, items: [P(1), P(2), P(3)] },
            { members: [{ id: P(22), name: 'Ann Two', libraryCount: 3 }, { id: P(23), name: 'Bo Two', libraryCount: 2 }], filmsTogether: 2, items: [P(4), P(5)], title: { kind: 'directors', name: 'Ann & Bo Two' } }],
        frequentCoStars: [],
        coStarGroups: [
            { members: [{ id: P(31), name: 'Cast A', libraryCount: 9 }, { id: P(32), name: 'Cast B', libraryCount: 8 }, { id: null, name: 'Cast C', libraryCount: 5 }, { id: P(34), name: 'Cast D', libraryCount: 4 }],
                filmsTogether: 3, items: [P(1), P(2), P(3)], title: { kind: 'series', name: 'Example Saga', id: P(90) } },
            { members: [{ id: P(35), name: 'Duo One', libraryCount: 3 }, { id: P(36), name: 'Duo Two', libraryCount: 2 }], filmsTogether: 2, items: [P(4), P(6)], title: { kind: 'members', surnames: ['One', 'Two'] } }],
        themes: [{ id: P(91), name: 'Example Theme', films: 3, collectionSize: 12, items: [P(1), P(4), P(6)] }],
        uiText: { oftenActsWith: 'Spelar ofta med', directedBy: 'Regisserad av', directsOften: 'Regisserar ofta', keepsComingBack: 'Återkommer i', filmCount: '{0} filmer', filmsOfCollection: '{0} av {1} filmer' },
    };
    const films = { Items: [{ Id: P(1), Name: 'Film One', ProductionYear: 2001 }, { Id: P(2), Name: 'Film Two', ProductionYear: 2004 }, { Id: P(3), Name: 'Film Three', ProductionYear: 2007 }] };

    await scenario('person page with library connections', {
        '/MediaInsights/web/config': { showInWebUi: true, fileTransformation: true, show: { connections: true } },
        ['/MediaInsights/Persons/' + id + '/Connections']: connections,
        '/Items': films,
        '/Users/': films,
    }, async (tab, seen, name, errors) => {
        const titles = await tab.locator('.mi-connections .sectionTitle').allTextContents();
        check(JSON.stringify(titles) === JSON.stringify(['Spelar ofta med', 'Regisserad av', 'Återkommer i']), 'rows in order with translated headings: ' + titles.join(' | '));
        const chips = await tab.locator('.mi-connections .mi-chip .mi-name').allTextContents();
        check(JSON.stringify(chips) === JSON.stringify(['Example Saga', 'One & Two', 'Dir One', 'Ann & Bo Two', 'Example Theme']), 'chip names: ' + chips.join(' | '));
        check((await tab.locator('.mi-connections .mi-chip').first().locator('.mi-av').count()) === 4
            && (await tab.locator('.mi-connections .mi-chip').first().locator('.mi-av').last().textContent()) === '+1', 'big group: three photos and "+1"');
        check((await tab.locator('.mi-connections .mi-count').allTextContents()).includes('3 av 12 filmer'), 'collection count wording');
        await tab.locator('.mi-connections .mi-chip').first().click();
        await tab.waitForTimeout(300);
        const detail = tab.locator('.mi-connections .mi-detail:not([hidden])');
        check(await detail.count() === 1, 'click opens one detail line');
        const text = await detail.textContent();
        check(/Example Saga/.test(text) && /Cast C/.test(text) && /Film One \(2001\)/.test(text) && /Film Three \(2007\)/.test(text), 'detail line: collection, members and films: ' + text);
        check(await detail.locator('a[href^="#/details?id=' + P(90) + '"]').count() === 1 && await detail.locator('a').count() === 7, 'links to the collection, the members with a page and the films');
        await tab.locator('.mi-connections .mi-chip').first().click();
        check(await tab.locator('.mi-connections .mi-detail:not([hidden])').count() === 0, 'second click closes it');
        check(!errors.filter(e => !/404/.test(e)).length, 'no console errors (404s are images and the insights call): ' + errors.join(' | '));
    });

    await scenario('film page: no connections', {
        '/MediaInsights/web/config': { showInWebUi: true, fileTransformation: true, show: { connections: true } },
        ['/MediaInsights/Items/' + id]: insights,
    }, async (tab) => {
        check(await tab.locator('.mi-connections').count() === 0 && await tab.locator('.mediaInsights').count() === 1, 'films keep their insights and get no connections block');
    });

    console.log(failures ? failures + ' failed' : 'all passed');
    process.exit(failures ? 1 : 0);
})();
