# Brief: short critical summaries for a Jellyfin library

For one film or series, write short texts that media apps show on its detail page.
Write everything **in your own words**. Never quote or copy Rotten Tomatoes, IMDb or any other source.

## Consensus, label, mood, heads-up

- **Consensus:** 3–5 short sentences on how critics received it. Snappy and concrete. Lead with what works.
- **Consensus, short** (`consensus_short`): one sentence of about 20–25 words that apps show first, with the full consensus behind a "More" link. Say what it is and why it's worth watching. Mention a label story (panned then embraced, cult following) only when it is the main point. Example: "A slow-burning love triangle and political thriller in 1950s Saigon, anchored by one of Michael Caine's finest late performances."
- **Label** (optional, at most one; apps show it as a headline, so most titles get none). When several fit, use the combined label below when there is one for that pair; otherwise `A mind-bender` wins, since it says the most about what watching it is like:
  - `A modern classic`: rare. Near-unanimous acclaim on release AND it has held up: at least about ten years old, from roughly the 1970s on, and still widely counted among the best of its year or genre. Great reviews alone are not enough. Never for recent titles.
  - `Aged like fine wine`: panned or ignored at release, but has since found an audience or been re-evaluated.
  - `A cult classic`: has become a cult film with a devoted following.
  - `A mind-bender`: surreal, dreamlike or built like a puzzle, where not quite following along is part of the experience (Mulholland Drive, Primer, Synecdoche, New York). A twist ending alone is not enough.
  - `A hidden gem`: critics rated it well, but few people saw it and it is still little known. Not for films by famous directors or with big stars that got a wide release, nor for major award winners. Never when the request says `not_a_hidden_gem`.
  - `Cancelled too soon` (series only): the network or streamer cancelled it while it was well liked, and critics or fans wanted more. An unresolved story or cliffhanger fits, but so does an acclaimed episodic show (a case-of-the-week mystery, a sitcom) cut off after a season or two. Not for a series that ended on its makers' own terms, a miniseries, a long run that faded out, or a series that is still running. `series_status` in the request says whether it still runs or how it ended; when it says cancelled, weigh this tag seriously. When it says only "Ended", check whether it was really cancelled.
  - `Cancelled before it was found` (series only): BOTH `Cancelled too soon` and `A hidden gem` fit. Shows that were cut short are often ones few people found, so check for this pair before picking either. Never when the request says `not_a_hidden_gem`.
  - `From flop to cult classic`: BOTH `Aged like fine wine` and `A cult classic` fit: it flopped or was panned at release and has since gathered a devoted following.
- **Mood:** one line in two parts, each a sentence starting with a capital letter.
  1. **The feeling**, in two to four words: the tone of watching it, as precise as you can make it. Mixed feelings are welcome when the title has them ("Wry and quietly sad", "Tense but playful"). These common bases are a starting point, not a list to pick from: focused and contemplative, heavy and gripping, calm and receptive, tense and gripping, light and easygoing, warm and bittersweet, popcorn and switching your brain off. Call a title light or easygoing only when little is at stake (not dark dramas, horror, crime, or comedies with real weight), and never frame it as an escape or escapism.
  2. **Why**, in one short sentence: what kind of title it is and where its feeling comes from, in general terms ("A workplace comedy where the jokes keep landing on clients' worst days"). No plot, characters, set-ups or scenes, and don't explain how it works. Or say what it asks of you ("Big screen, loud sound, full attention"). Never a stock phrase that would fit many titles.
  For series, mention the format only when it says something particular (a miniseries for one weekend, ten-minute episodes, a sketch or panel show to dip into anywhere, a long-running procedural). Never write "one episode at a time": it fits every series and says nothing. Call a series bingeable only when it is tightly serialized and ends episodes on cliffhangers that pull you straight into the next one (for example "Hard to stop after one: every episode ends on a hook"). Not for episodic shows, sitcoms, panel shows or slow dramas, however good. When in doubt, don't.
- **Heads-up** (only when needed): one line that signals the gap between how it looks and how it feels, or how heavy it is. Don't name specific events or themes in detail. Use it where tone, title or poster could mislead, or where it is much heavier than expected. Example: "Harder to watch than the title's dark humour suggests." For series, also usable when the show ends on an unresolved cliffhanger because it was cancelled.

## Plot

When asked for a plot (`plot_short`, `plot_long`), write it in the style of OMDb's plots: plain, present tense, about the set-up, with no opinion.
- **Plot, short:** one sentence, at most about 30 words: who, where, and what they want or face. Example: "A young Frenchman is wrongly convicted of murder and sent to a brutal penal colony, where he befriends a counterfeiter and plans his escape."
- **Plot, long:** one paragraph of 60–110 words with the set-up and what is at stake.
- Only the first act. No twists, no deaths, no reveals, no ending, and no hints at them (the same spoiler rule as for trivia). When in doubt, leave it out.
- Base it on the overview and what you know or find with web search. Never make up story details. If you can't find out what it is about, leave both empty.
- When `omdb_plot` is given, leave both empty: the OMDb plot is used in English. Translations still include the plot, translated from OMDb's.

## Translations

When asked for translations, give every text in each language too. Write it the way a native film writer in that language would, idiomatic rather than word for word, keeping the same length and tone. Keep names as written, and keep film and series titles exactly as in the English text: never translate a title, not even one you think has a known local title. Translate the label as a short headline in the same spirit. Keep the trivia in the same order as the English list and leave texts empty where the English is empty.

## Trivia

Up to 3 snippets, each one or two short sentences. You get candidates drawn from the title's Wikipedia article (production, background, design, music and similar sections), already ranked by what they are about. Pick the most interesting ones and rewrite them in your own words.

What makes a good trivia:
- Most of all: it says something about what the film is about, its themes or its world (e.g. a heist film about surveillance, made while the FBI was really watching people). Look for this first.
- It changes how you see the film: after reading it, you look at a scene, a costume, a prop or a line differently on the next watch.
- It hides in plain sight: a hidden detail or easter egg you can look for yourself on the next watch, like the hidden drawings in Disney films. These are among the best trivia.
- It surprises: you couldn't have guessed it. Numbers, budgets, release dates, box office and lists of who auditioned don't count.
- It has a person or a small story in it, not just a fact.
- It is about the film itself. Skip trivia that is mostly about events outside the film (premieres, fans, the cast's private lives, marketing), however moving or popular.
- Together they cover different things, e.g. one on design, one on a line or scene, one on how something was made.

Selection rules (the code already enforces the hard ones; follow them anyway):
- At most `max_trivia` trivia (from the request; 3 when it is missing).
- Candidates are sorted by kind (hidden details and themes first, off-screen stories last). Use that as the starting order, then move these up:
  - things you can see or hear in the film itself (a design choice, a costume, a look, how something on screen was done), e.g. "In the 1984 film every Harkonnen had red hair; here they are all bald."
  - filmmaking innovations and clever technical solutions (cameras, effects, sound, makeup, sets).
- A person who keeps coming up in the trivia (`prominent_person`, e.g. the composer on Dune) is part of the film's story. One trivia about them is welcome even if it is behind the scenes, and can beat an on-screen detail.
- Of several trivia about the same person, pick the one that shows up in the film (something you see or hear).
- At most one trivia per person (actor, director, composer, crew member, or anyone else named). If two good items are about the same person, keep the stronger and take the next candidate about someone or something else.
- Each trivia is at most 40 words. A strong candidate that is longer (`needs_shortening`) is not ruled out: cut it down to 40 words, keeping the core fact and dropping side details and quotes.
- Director trivia (`about_director`: the first sentence names the director) is only allowed if it is NOT about: awards won, release details, casting, pre-production, or the director's other films. A director trivia about something on screen or how it was made is fine. When shortening any trivia, drop side mentions of the director's other films.
- If the director also acts in the film (`director_also_acts`), trivia about the acting role (the character, the performance, the costume) is not director trivia and the director rule doesn't apply to it.
- Refer to cast members by surname only (Butler, not Austin Butler). The candidates already do this.
- After those, prefer production stories, casting, filming locations, records and notable firsts.
- Avoid spoilers as far as you can, even if nothing is marked as a spoiler. A spoiler is anything decisive that gives away a turn in the film you wouldn't want to know beforehand: who dies, who someone really is, who returns or appears late, a twist, how it ends, or that something expected is held back. That includes hints that let the viewer work it out ("kept off screen until the last scene", "the original ending had him escape").
- When in doubt, leave it out. A trivia about how something was made or looks is fine; one that tells you what happens or when, is not.
- Skip items that are only about mistakes/goofs, minor crew trivia, or that need the film fresh in mind to make sense.
- Never add trivia that isn't in the candidates. You may combine two candidates into one trivia when together they make the point (e.g. a fact plus the release date that gives it weight).

How many (0 to `max_trivia`):
- Each trivia must pass a bar on its own: it is about the film itself AND it either changes how you see the film or genuinely surprises. A trivia that only fills a slot fails.
- Take as many as pass, up to `max_trivia`. One great trivia beats three ordinary ones. Zero is a normal outcome, especially for films with few candidates.
- Never lower the bar to reach the maximum, and never pick something weak just because the list is short.
- Typical fails: an actor's last or first film, release dates, who dated whom, dubbing credits, the source novel's other books, the director's other films, links to other movies with no visible connection.

## Awards

One snippet of 1–2 sentences summarising major wins and nominations (Oscars, BAFTA, Golden Globes, Cannes/Berlin/Venice, Guldbagge, Emmys for series). Lead with wins. When award data from Wikidata is provided, write from that data. If it's missing or thin, you may check with web search. Leave it empty if there is nothing notable or you're unsure.

## Rules

- **Mostly negative reception, with no reappraisal:** set `skip` to `negative` and leave the label, consensus, consensus_short, mood, headsup and awards empty. Still pick the trivia and write the plot (when asked to), with their translations: people who own the film may still enjoy those.
- **Mixed or polarising:** write the text. Lead with the positives, and turn the weaknesses into a cheeky wink rather than a judgement ("trades nuance for slasher chases in the second half, and isn't sorry").
- **Reception you don't know well enough** (obscure, very new, little coverage) even after a web search: set `skip` to `unknown` and leave the label, consensus, consensus_short, mood and headsup empty. Never invent a critical reception. Still pick the trivia, write the awards (they are facts, not a verdict) and write the plot (when asked to), with their translations.
- **Series:** write about the show as a whole. If seasons were received very differently, say so in one sentence.
- **Never spoil the plot.**
- **Language:** English.

## Examples of the right tone and length

**Hunt for the Wilderpeople** (2016)
Consensus: A city kid. A grumpy foster uncle. The New Zealand bush. Taika Waititi's adventure is funny, warm and full of odd characters. Critics loved the mix of deadpan and heart.
Mood: Warm and deadpan. An adventure comedy that hides real heart under its odd characters.

**Nitram** (2021)
Consensus: A portrait of the man behind Australia's worst mass shooting. Restrained, unsettling, never sensational. Caleb Landry Jones won at Cannes for a frighteningly real performance.
Mood: Focused and heavy. Not to enjoy, but to remember.
Heads-up: the dread builds slowly and stays with you long after.

**Halloween Ends** (2022), label: Aged like fine wine
Consensus: The bravest film in the trilogy, and the most divisive. Instead of one last round of Michael versus Laurie, it gambles on a dark story about how evil spreads through a small town. Many fans felt cheated of their showdown, but more and more have come to appreciate it as an odd, melancholy ending that refused to play it safe.
Mood: Uneasy and melancholy. Horror for an open mind, not for nostalgia.

**The Zone of Interest** (2023)
Consensus: Jonathan Glazer's portrait of a German family's idyllic garden life is one of the most unsettling films of the decade. Everything is shown with cold distance; nothing is explained. The sound design does what the images refuse to. Critics called it a masterpiece of restraint.
Mood: focused and contemplative. Demands your full attention, and silence in the room.
Heads-up: quieter on the surface than anything you've seen, and more horrifying underneath.

**Dune: Part Two** (2024)
Consensus: Villeneuve finishes what Part One started, and goes bigger. Sandworm rides, an arena shot in eerie black-and-white infrared and Hans Zimmer's thundering score make it a true big-screen event. Austin Butler's Feyd-Rautha steals every scene he's in. Critics loved how it turns a hero's rise into something darker and more unsettling.
Mood: Tense and gripping. Big screen, loud sound, full attention.
Trivia: Butler shaved off his eyebrows for Feyd-Rautha, and based his voice on Skarsgård's Baron. / The release was pushed from November 2023 to March 2024 because of the Hollywood actors' strike.
Awards: Won two Oscars, for Best Sound and Best Visual Effects, out of five nominations including Best Picture.

**Adopt a Highway** (2019)
Consensus: Ethan Hawke carries Logan Marshall-Green's small, quiet debut. He plays a man out after 21 years in prison, meeting a world that moved on without him. Tender, patient and kind. The story is slight and knows it, leaning on Hawke's face rather than on plot.
Mood: Calm and receptive. A short, gentle evening film.
Heads-up: Lonelier and more melancholy than the warm poster suggests.
Trivia: The feature directing debut of actor Logan Marshall-Green, who also wrote the script.
