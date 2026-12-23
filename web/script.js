// Nova Commander website - language and theme switch, clickable app window, playable panels, latest release info. No trackers, no cookies.
(() => {
  const REPO = "LUKICSLA/NovaCommander";

  /* ---------- Translations (EN is in the HTML, SK lives here) ---------- */
  const SK = {
    "nav.features": "Funkcie",
    "nav.try": "Vyskúšaj",
    "nav.safety": "Bezpečnosť",
    "nav.download": "Stiahnuť",
    "hero.eyebrow": "Zadarmo a open source pre Windows 10 a 11",
    "hero.title": "Dva panely.<br><span class=\"grad\">Žiadne čakanie.</span>",
    "hero.lead": "Nova Commander je dvojpanelový správca súborov, ktorý je svižný aj v priečinku so 100 000 súbormi. Nájde každý súbor, kým píšeš, archívy a servery otvára ako priečinky a zmeny z Gitu ukazuje priamo pri súboroch.",
    "hero.download": "Stiahnuť pre Windows",
    "hero.more": "Vyskúšať v prehliadači",
    "hero.meta": "Bez reklám, bez telemetrie a bez účtu.",
    "feat.title": "Čo v ňom nájdeš",
    "demo.path": "C:\\Nova Commander\\Funkcie",
    "demo.stat": "11 priečinkov",
    "demo.view": "Rýchly náhľad",
    "demo.palette": "Search commands...",
    "demo.note": "Vyber funkciu vľavo a druhý panel ju ukáže, presne ako rýchly náhľad v aplikácii. Súbory sú len príklad a samotná aplikácia je v angličtine.",
    "f.copy.t": "Kopírovanie a presun",
    "f.copy.q": "Keď sa prenos musí dokončiť, a to správne.",
    "f.copy.l": "<li>Pozastavenie, pokračovanie a fronta: veľké prenosy na seba počkajú, namiesto toho aby sa bili o disk</li><li>Každú kópiu vie znova prečítať z disku a porovnať so zdrojom</li><li>V rámci jedného pevného disku po jednom súbore, na SSD veľa naraz</li><li><kbd>Ctrl+C</kbd> a <kbd>Ctrl+V</kbd> fungujú spolu s Prieskumníkom</li>",
    "f.search.t": "Okamžité hľadanie",
    "f.search.q": "Keď vieš názov, ale nie miesto.",
    "f.search.l": "<li>Výsledky zo všetkých diskov, kým píšeš, priamo v paneli</li><li>Filtre ako <code>ext:jpg,png</code>, <code>size:&gt;100M</code> alebo <code>modified:&lt;7d</code></li><li>Výsledky sú bežné súbory: rovno ich kopíruj, premenuj, zabaľ alebo zmaž</li><li>Hľadanie si ulož ako inteligentný priečinok, ktorý je vždy aktuálny</li>",
    "f.archive.t": "Archívy",
    "f.archive.q": "Keď z veľkého archívu potrebuješ jediný súbor.",
    "f.archive.l": "<li>ZIP, 7Z, RAR, TAR a ďalšie sa cez <kbd>Enter</kbd> otvoria ako priečinok</li><li>ZIP, 7Z a PBO zmeníš priamo: pridávanie, premenovanie, mazanie, úpravy</li><li>Balenie do ZIP, TAR, PBO alebo 7Z, ak chceš, aj s heslom</li><li>Archív sa nahradí až vtedy, keď je nový kompletný</li>",
    "f.net.t": "FTP a SFTP",
    "f.net.q": "Keď polovica tvojich súborov žije na serveri.",
    "f.net.l": "<li>Server sa otvorí v paneli a správa sa ako lokálny priečinok</li><li><kbd>F4</kbd> upraví súbor na serveri a ponúkne nahratie zmeny</li><li>Heslo alebo súkromný kľúč, kľúč servera si zapamätá</li><li>Uložené heslá sú zašifrované pre tvoj účet Windows</li>",
    "f.vcs.t": "Git a SVN",
    "f.vcs.q": "Keď chceš pred commitom vidieť, čo sa zmenilo.",
    "f.vcs.l": "<li>Stav každého súboru vo vlastnom stĺpci, vetva v stavovom riadku</li><li>Commit, pull, fetch, stage aj zmena vetvy priamo z panela</li><li>SVN log, konflikty a porovnanie s BASE</li><li>Všetky zmenené súbory repozitára v jednom zozname</li>",
    "f.rename.t": "Hromadné premenovanie",
    "f.rename.q": "Keď je priečinok plný názvov ako IMG_4127.",
    "f.rename.l": "<li>Masky názvov, počítadlá, dátumy a veľkosť písmen</li><li>Hľadanie a nahradenie, aj s regulárnymi výrazmi</li><li>Živý náhľad, ktorý upozorní na rovnaké názvy</li><li>Celé premenovanie sa dá vrátiť späť</li>",
    "f.sync.t": "Synchronizácia a porovnanie",
    "f.sync.q": "Keď majú byť dva priečinky rovnaké a nie sú.",
    "f.sync.l": "<li>Porovnanie podľa dátumu a veľkosti alebo podľa obsahu</li><li>Smer pri každom súbore zmeníš kliknutím</li><li>Rozdiely v texte vedľa seba, binárne súbory po bajtoch</li><li>Kontrolné súčty od CRC32 po SHA-512 a xxHash64, vytvorenie aj overenie</li>",
    "f.space.t": "Obsadenie disku",
    "f.space.q": "Keď je disk plný a nikto nevie prečo.",
    "f.space.l": "<li>Veľkosti priečinkov hneď po otvorení</li><li>Najväčšie a naposledy zmenené súbory pod každým priečinkom</li><li>Duplikáty za pár sekúnd, najstaršia kópia ostane neoznačená</li><li>Prázdne priečinky v zozname, pripravené na zmazanie</li>",
    "f.view.t": "Prehliadač a editor",
    "f.view.q": "Keď sa potrebuješ len pozrieť dnu.",
    "f.view.l": "<li>Náhľady obrázkov, videa, PDF a Office, pre ostatné hex</li><li>Zvýraznenie pre C#, JSON, Python, SQL, SQF a ďalšie</li><li>Rýchly náhľad v druhom paneli sleduje kurzor</li><li>Vstavaný editor zachová pôvodné kódovanie</li>",
    "f.tidy.t": "Upratanie a polička",
    "f.tidy.q": "Keď sa Stiahnuté vymkli z rúk.",
    "f.tidy.l": "<li>Voľné súbory roztriedi podľa typu, mesiaca alebo prípony</li><li>Najprv súhrn, a <kbd>Ctrl+Z</kbd> vráti všetko späť</li><li>Polička zozbiera súbory z viacerých priečinkov na jedno kopírovanie</li><li>Pracovné priestory si pamätajú karty oboch panelov</li>",
    "f.arma.t": "Nástroje pre Armu 3",
    "f.arma.q": "Keď robíš mody alebo misie.",
    "f.arma.l": "<li>PBO sa otvorí ako priečinok a zabalí sa späť aj s prefixom</li><li>Binarizované configy ako čitateľný text</li><li>PAA textúry, podpisovanie a kľúče s bezplatnými Arma 3 Tools</li><li>Zvýraznenie SQF v prehliadači aj editore</li>",
    "try.title": "Skús si, ako sedí v ruke",
    "try.sub": "Tieto dva panely naozaj fungujú. Klikni do jedného, pohybuj sa šípkami a skopíruj niečo na druhú stranu. Tvojich skutočných súborov sa to nedotkne.",
    "try.note": "<kbd>Tab</kbd> prepne panel, <kbd>Backspace</kbd> ide o úroveň vyššie. Kým je panel aktívny, <kbd>F5</kbd> kopíruje a neobnoví stránku.",
    "k.open": "Otvoriť",
    "k.mark": "Označiť",
    "k.copy": "Kopírovať",
    "k.move": "Presunúť",
    "k.del": "Zmazať",
    "k.undo": "Späť",
    "speed.title": "Rýchly, no počítač nechá tebe",
    "speed.sub": "Kopírovanie, hľadanie aj hashovanie bežia na pozadí na všetkých jadrách procesora, takže v paneloch môžeš pokojne pracovať ďalej.",
    "speed.ui.t": "Okno nikdy nezamrzne",
    "speed.ui": "Kreslia sa len riadky, ktoré vidíš, takže priečinok so 100 000 súbormi sa posúva ako ten s desiatimi.",
    "speed.disk.t": "Pozná tvoje disky",
    "speed.disk": "Pevné disky dostanú vždy jeden súbor, aby hlavička neskákala sem a tam. SSD dostanú veľa súborov naraz.",
    "speed.index.t": "Index sa neplete do cesty",
    "speed.index": "Prehľadáva s nízkou prioritou a počas kopírovania čaká. Na milión súborov potrebuje asi 80 až 100 MB pamäte a dá sa vypnúť.",
    "sec.title": "Tvoje súbory sú prvé",
    "sec.sub": "Správca súborov hýbe vecami, o ktoré nechceš prísť. Nova Commander po sebe kontroluje a dovolí ti vrátiť sa späť.",
    "sec.never": "Na čo sa môžeš spoľahnúť",
    "sec.half.t": "Nenechá napoly zapísaný súbor",
    "sec.half": "Editor aj zmeny v archívoch najprv zapíšu celý nový súbor a až potom nahradia starý",
    "sec.ver.t": "Neuverí zlej kópii",
    "sec.ver": "So zapnutým overením sa kópia, ktorá nesedí, odstráni a ohlási a zdroj presunu ostane",
    "sec.slip.t": "Nerozbalí nič mimo priečinka",
    "sec.slip": "Položky archívu, ktoré mieria mimo cieľového priečinka, preskočí",
    "sec.pw.t": "Neuloží čitateľné heslá",
    "sec.pw": "Uložené heslá k serverom sú zašifrované cez Windows DPAPI len pre tvoj účet",
    "sec.yours": "Čo vrátiš späť alebo rozhodneš ty",
    "sec.undo.t": "Späť cez Ctrl+Z",
    "sec.undo": "Kopírovanie, presun, premenovanie aj nový priečinok, až 50 krokov dozadu",
    "sec.bin.t": "Najprv do koša",
    "sec.bin": "<kbd>F8</kbd> presúva do koša; trvalé a bezpečné mazanie majú vlastné skratky",
    "sec.prev.t": "Vidíš to vopred",
    "sec.prev": "Hromadné premenovanie, synchronizácia, upratanie aj nahradenie v súboroch ukážu výsledok skôr, než sa niečo zmení",
    "sec.old.t": "Staršie verzie späť",
    "sec.old": "Predchádzajúce verzie súboru či priečinka z tieňových kópií Windows, bez administrátorských práv",
    "sec.note": "Každá dokončená operácia sa zapíše do logu v <code>%AppData%\\NovaCommander\\Logs</code>. Dá sa to vypnúť.",
    "dl.title": "Stiahni si Nova Commander",
    "dl.sub": "Windows 10 alebo 11, 64-bit. Inštaluje sa bez admin práv, nepotrebuje .NET a aktualizuje sa sám.",
    "dl.btn": "Stiahnuť",
    "dl.zip": "Portable zip",
    "dl.nightly": "Nightly verzia",
    "dl.all": "Všetky verzie a zmeny",
    "dl.s1.t": "Spusti inštalátor",
    "dl.s1": "Alebo rozbaľ portable zip kamkoľvek a spusti NovaCommander.exe.",
    "dl.s2.t": "Prejdi cez SmartScreen",
    "dl.s2": "Súbor nie je digitálne podpísaný, takže Windows môže zobraziť varovanie. Klikni na <em>Ďalšie informácie</em> a potom <em>Spustiť aj tak</em>.",
    "dl.s3.t": "Keď nevieš ako ďalej, stlač F1",
    "dl.s3": "Vstavaná príručka sa otvorí pri téme okna, v ktorom si. <kbd>Ctrl+Shift+P</kbd> nájde každý príkaz podľa názvu.",
    "know.title": "Dobré vedieť",
    "know.port.t": "Vezmi si ho na USB kľúč",
    "know.port": "Vedľa NovaCommander.exe daj prázdny súbor <code>portable.txt</code>. Nastavenia aj index súborov potom ostanú v priečinku <code>Data</code> hneď vedľa.",
    "know.ext.t": "Niečo potrebuje ďalšie programy",
    "know.ext": "Git, SVN a zmeny v archívoch 7Z potrebujú Git for Windows, svn.exe a 7-Zip. Keď sú nainštalované, nájdu sa samy.",
    "know.ch.t": "Stable alebo Nightly",
    "know.ch": "Stable dostáva otestované vydania. Nightly sa zostaví každú noc, keď pribudlo niečo nové. Prepneš to v nastaveniach.",
    "know.me.t": "Osobný projekt",
    "know.me": "Nova Commander robí jeden vývojár a je bez záruky. Našiel si chybu? <a href=\"https://github.com/LUKICSLA/NovaCommander/issues\" target=\"_blank\" rel=\"noopener\">Nahlás ju na GitHube</a>.",
    "tour.stop": "Zastaviť prehliadku",
    "tour.play": "Prehrať prehliadku",
    "foot.src": "Zdrojový kód",
    "foot.kofi": "Kúp mi kávu ☕"
  };
  const EN = {};
  document.querySelectorAll("[data-i18n]").forEach(el => { EN[el.dataset.i18n] = el.innerHTML; });
  EN["tour.stop"] = "Stop the tour";
  EN["tour.play"] = "Play the tour";

  const store = {
    get: k => { try { return localStorage.getItem(k); } catch { return null; } },
    set: (k, v) => { try { localStorage.setItem(k, v); } catch { /* ignore */ } }
  };
  const $ = id => document.getElementById(id);
  const reduced = matchMedia("(prefers-reduced-motion: reduce)").matches;
  const dict = () => (lang === "sk" ? SK : EN);
  const L = (en, sk) => (lang === "sk" ? sk : en);
  const num = s => (lang === "sk" ? String(s).replace(".", ",") : String(s));

  /* ---------- Language ---------- */
  let lang = store.get("lang") || (/^(sk|cs)/i.test(navigator.language) ? "sk" : "en");
  const langBtn = $("lang");

  function applyLang() {
    const d = dict();
    document.querySelectorAll("[data-i18n]").forEach(el => {
      const v = d[el.dataset.i18n];
      if (v !== undefined) el.innerHTML = v;
    });
    document.documentElement.lang = lang;
    langBtn.textContent = lang === "sk" ? "EN" : "SK";
    renderFigures();
    syncTour();
    say();
    draw();
  }
  langBtn.addEventListener("click", () => {
    lang = lang === "sk" ? "en" : "sk";
    store.set("lang", lang);
    applyLang();
  });

  /* ---------- Theme: OS preference, or the stored choice ---------- */
  const themeBtn = $("theme");
  const osDark = matchMedia("(prefers-color-scheme: dark)");
  const isDark = () => (document.documentElement.dataset.theme || (osDark.matches ? "dark" : "light")) === "dark";
  const MOON = '<path d="M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z"/>';
  const SUN = '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>';
  function syncThemeIcon() {
    themeBtn.querySelector("svg").innerHTML = isDark() ? SUN : MOON;
    document.querySelector('meta[name="theme-color"]').content = isDark() ? "#0b0d17" : "#f5f6fc";
  }
  themeBtn.addEventListener("click", () => {
    const next = isDark() ? "light" : "dark";
    document.documentElement.dataset.theme = next;
    store.set("theme", next);
    syncThemeIcon();
  });
  osDark.addEventListener("change", syncThemeIcon);

  /* ---------- Feature list: tabs with arrow keys ---------- */
  const tabs = [...document.querySelectorAll(".row")];
  const narrow = matchMedia("(max-width: 860px)");
  function openPage(id, focus) {
    if (focus) stopTour();
    tabs.forEach(t => {
      const on = t.id === "t-" + id;
      t.setAttribute("aria-selected", on);
      t.tabIndex = on ? 0 : -1;
      $("p-" + t.id.slice(2)).classList.toggle("on", on);
      if (on && focus) t.focus({ preventScroll: narrow.matches });
    });
    play($("p-" + id));
    // on a phone the quick view is below the list, so bring it into view
    if (focus && narrow.matches) document.querySelector(".view").scrollIntoView({ block: "nearest" });
  }
  tabs.forEach((t, i) => {
    t.addEventListener("click", () => openPage(t.id.slice(2), true));
    t.addEventListener("keydown", e => {
      const to = { ArrowDown: i + 1, ArrowRight: i + 1, ArrowUp: i - 1, ArrowLeft: i - 1, Home: 0, End: tabs.length - 1 }[e.key];
      if (to === undefined) return;
      e.preventDefault();
      openPage(tabs[(to + tabs.length) % tabs.length].id.slice(2), true);
    });
  });
  function play(panel) {
    if (reduced) return;
    panel.classList.remove("play");
    void panel.offsetWidth; // restarts the CSS animations
    panel.classList.add("play");
  }

  /* ---------- Tour: the list moves on by itself until someone takes over ----------
     The line under the current row is a CSS animation; when it ends, the next feature opens.
     So the tour waits by itself while the line is paused (mouse over the window, window out of view). */
  const appEl = document.querySelector(".app");
  const tourBtn = $("tour");
  function syncTour() {
    const on = appEl.classList.contains("touring");
    tourBtn.hidden = reduced;
    tourBtn.classList.toggle("on", on);
    tourBtn.textContent = dict()[on ? "tour.stop" : "tour.play"];
  }
  function stopTour() { appEl.classList.remove("touring"); syncTour(); }
  function startTour() { appEl.classList.add("touring"); syncTour(); }
  tourBtn.addEventListener("click", () => {
    if (appEl.classList.contains("touring")) stopTour(); else startTour();
  });
  appEl.addEventListener("pointerdown", stopTour);
  appEl.addEventListener("focusin", e => { if (e.target.matches(":focus-visible")) stopTour(); });
  appEl.addEventListener("animationend", e => {
    if (e.animationName !== "tour-line") return;
    const next = tabs.findIndex(t => t.getAttribute("aria-selected") === "true") + 1;
    if (next === tabs.length) stopTour(); // one round is enough
    openPage(tabs[next % tabs.length].id.slice(2));
  });
  if ("IntersectionObserver" in window) {
    new IntersectionObserver(([e]) => appEl.classList.toggle("away", !e.isIntersecting), { threshold: .25 }).observe(appEl);
  }

  /* ---------- Small pictures of the features (illustration only, invented data) ---------- */
  function renderFigures() {
    const r = (a, b, sub) => `<div class="r"><span>${a}${sub ? `<small>${sub}</small>` : ""}</span><b>${b}</b></div>`;
    const total = (a, b) => `<div class="total"><span>${a}</span><b>${b}</b></div>`;
    const card = (a, b, w, sub) => `<div class="card"><div class="r"><b>${a}</b><span class="dim">${b}</span></div><div class="track"><i style="--w:${w}%"></i></div><small style="margin-top:6px">${sub}</small></div>`;
    const st = (k, name, what) => `<div class="r st"><i class="${k}">${k === "Q" ? "?" : k}</i><span>${name}</span><span class="dim">${what}</span></div>`;
    const ren = (a, b) => `<div class="r names"><span class="dim">${a}</span><em>→</em><b>${b}</b></div>`;
    const side = (a, m, b) => `<div class="r side"><span${a ? "" : ' class="dim"'}>${a || "–"}</span><em>${m}</em><span${b ? "" : ' class="dim"'}>${b || "–"}</span></div>`;
    const src = lines => `<div class="src">${lines.map(x => `<span>${x}</span>`).join("")}</div>`;
    const gb = n => num(n) + " GB";
    const FIG = {
      copy: card(L("Copying to E:\\Backup", "Kopírujem do E:\\Backup"), "412 MB/s", 68, L("Holiday 2026 · 31 of 46 files · 9 s left", "Dovolenka 2026 · 31 zo 46 súborov · ostáva 9 s")) +
        card(L("Verifying Projects.7z", "Overujem Projects.7z"), "xxHash64", 41, L("read again from the disk and compared", "znova čítam z disku a porovnávam")) +
        `<div class="r"><span class="dim">${L("Queued: Videos to NAS", "Vo fronte: Videos na NAS")}</span><b>${gb(38.2)}</b></div>`,
      search: `<div class="query"><span>invoice ext:pdf</span></div>` + r("invoice-2026-11.pdf", "184 KB", "D:\\Documents\\2026") + r("invoice_hosting.pdf", "96 KB", "C:\\Users\\Me\\Downloads") + r("Invoice 0042.pdf", "210 KB", "E:\\Archive\\Clients") +
        total(L("3 matches", "3 zhody"), "4 ms"),
      archive: r("photos.zip\\2026\\beach.jpg", "4.1 MB".replace(".", L(".", ","))) + r("photos.zip\\2026\\sunset.jpg", "3.7 MB".replace(".", L(".", ","))) + r("backup.7z\\settings.json", "12 KB") + r("old.rar\\readme.txt", "2 KB") +
        total(L("Opened like folders", "Otvorené ako priečinky"), "ZIP · 7Z · RAR · TAR"),
      net: `<div class="query" style="border-color:var(--line)">sftp://web@example.com/var/www</div>` + r("index.html", "22 KB", L("open in the editor", "otvorený v editore")) + r("style.css", "21 KB") + r("assets", L("folder", "priečinok")) +
        total(L("index.html changed", "index.html zmenený"), L("Upload?", "Nahrať?")),
      vcs: st("M", "MainWindow.xaml", L("modified", "zmenený")) + st("M", "FilePanel.cs", L("modified", "zmenený")) + st("A", "SmartFolder.cs", L("added", "pridaný")) + st("D", "OldSearch.cs", L("deleted", "zmazaný")) + st("Q", "notes.txt", L("not tracked", "nesledovaný")) +
        total("main ↑2 ↓0", L("5 changes", "5 zmien")),
      rename: `<div class="query"><span>${L("Holiday", "Leto")} [YMD] [C:3]</span></div>` + ["IMG_4127", "IMG_4128", "IMG_4131", "DSC00012"].map((n, i) => ren(n + ".jpg", `${L("Holiday", "Leto")} 20260714 00${i + 1}.jpg`)).join("") +
        total(L("Name clashes", "Rovnaké názvy"), L("none", "žiadne")),
      sync: side("report.docx", "→", L("older", "starší")) + side("budget.xlsx", "=", "budget.xlsx") + side("", "←", "photo-edit.psd") + side("plan.md", "→", "") + side("logo.svg", "=", "logo.svg") +
        total(L("To copy", "Skopíruje sa"), L("3 files", "3 súbory")),
      space: [["Games", 212], ["Videos", 96], ["Projects", 41], ["Downloads", 38]].map(([n, v]) => `<div class="card"><div class="r" style="min-height:0"><b>${n}</b><span class="dim">${gb(v)}</span></div><div class="track"><i style="--w:${v / 2.12}%"></i></div></div>`).join(""),
      view: src(["<b>public static</b> <u>string</u> Greet(<u>string</u> name)", "{", "    <b>if</b> (name.Length == 0)", "        <b>return</b> <q>\"Hello, stranger\"</q>;", "    <b>return</b> $<q>\"Hello, {name}\"</q>;", "}"]) + total("Greeter.cs", "UTF-8 · C#"),
      tidy: [["Images", 48], ["Documents", 23], ["Archives", 12], ["Programs", 9]].map(([n, v]) => r(`Downloads\\${n}`, v + " " + L("files", "súborov"))).join("") + total(L("92 files into 4 folders", "92 súborov do 4 priečinkov"), "Ctrl+Z"),
      arma: src(["<b>class</b> <u>CfgPatches</u> {", "    <b>class</b> <u>MyMission</u> {", "        requiredVersion = 2.18;", "        requiredAddons[] = {<q>\"A3_Data_F\"</q>};", "    };", "};"]) + total("my_mission.pbo\\config.bin", L("readable", "čitateľný"))
    };
    document.querySelectorAll("[data-fig]").forEach(el => {
      el.innerHTML = FIG[el.dataset.fig];
      [...el.querySelectorAll(".r, .src span")].forEach((x, i) => x.style.setProperty("--i", i));
    });
  }

  /* ---------- Playable panels: a tiny file system in memory ---------- */
  const F = (n, kb) => ({ n, kb });
  const D = (n, ...d) => ({ n, d });
  let disk = {
    left: D("D:\\", D("Photos", F("beach.jpg", 4198), F("mountains.jpg", 5120), F("sunset.jpg", 3788)), D("Projects", D("website", F("index.html", 22), F("style.css", 21)), F("todo.md", 3)), F("budget.xlsx", 84), F("holiday.mp4", 734003), F("report.docx", 412), F("song.flac", 31744)),
    right: D("E:\\", D("Backup", F("report-old.docx", 398)), D("Music"), F("readme.txt", 2))
  };
  const side = { left: { path: [], cur: 0, marks: new Set() }, right: { path: [], cur: 0, marks: new Set() } };
  let active = "left", undo = [], busy = false, fresh = new Set(), message = null;
  const other = s => (s === "left" ? "right" : "left");
  const folder = (s, path = side[s].path) => path.reduce((d, n) => d.d.find(x => x.n === n), disk[s]);
  const size = x => (x.d ? x.d.reduce((a, c) => a + size(c), 0) : x.kb);
  const human = kb => (kb >= 1048576 ? num((kb / 1048576).toFixed(1)) + " GB" : kb >= 1024 ? num((kb / 1024).toFixed(1)) + " MB" : kb + " KB");
  const items = s => {
    const list = [...folder(s).d].sort((a, b) => !!b.d - !!a.d || a.n.localeCompare(b.n));
    return side[s].path.length ? [{ n: "..", up: true, d: [] }, ...list] : list;
  };
  const files = n => (lang === "sk" ? n + (n === 1 ? " položka" : n < 5 ? " položky" : " položiek") : n + (n === 1 ? " item" : " items"));

  function draw() {
    for (const s of ["left", "right"]) {
      const el = $(s), st = side[s], list = el.querySelector(".list"), all = items(s);
      st.cur = Math.max(0, Math.min(st.cur, all.length - 1));
      el.classList.toggle("active", s === active);
      el.querySelector(".path span").textContent = disk[s].n + st.path.join("\\");
      list.setAttribute("aria-label", L(s === "left" ? "Left panel" : "Right panel", s === "left" ? "Ľavý panel" : "Pravý panel"));
      list.innerHTML = all.map((x, i) => `<div class="item${x.d ? " dir" : ""}${i === st.cur ? " cur" : ""}${st.marks.has(x.n) ? " marked" : ""}${fresh.has(s + x.n) ? " new" : ""}" role="option" id="${s}-${i}" data-i="${i}" aria-selected="${st.marks.has(x.n)}"><svg aria-hidden="true"><use href="#i-${x.d ? "dir" : "file"}"/></svg><span>${x.n}</span><small>${x.up ? "" : human(size(x))}</small></div>`).join("");
      if (all.length) list.setAttribute("aria-activedescendant", `${s}-${st.cur}`); else list.removeAttribute("aria-activedescendant");
      const row = list.children[st.cur];
      if (row) { // keep the cursor in view without scrolling the page
        if (row.offsetTop - list.offsetTop < list.scrollTop) list.scrollTop = row.offsetTop - list.offsetTop - 6;
        const over = row.offsetTop - list.offsetTop + row.offsetHeight - list.clientHeight;
        if (over > list.scrollTop) list.scrollTop = over + 6;
      }
      const m = all.filter(x => st.marks.has(x.n));
      el.querySelector(".stat").textContent = m.length
        ? L("Selected: ", "Označené: ") + files(m.length) + ", " + human(m.reduce((a, x) => a + size(x), 0))
        : files(folder(s).d.length);
    }
    fresh.clear();
  }
  function say(fn, percent) { // the message is a function, so it can be said again in the other language
    if (fn) message = fn;
    const [title, text] = message ? message() : [L("Ready", "Pripravené"), L("Pick a file and press F5", "Vyber súbor a stlač F5")];
    $("job-t").textContent = title;
    $("job-s").textContent = text;
    if (percent !== undefined) $("job-b").style.setProperty("--w", percent + "%");
  }
  const chosen = () => {
    const st = side[active], all = items(active).filter(x => !x.up);
    const marked = all.filter(x => st.marks.has(x.n));
    const cur = items(active)[st.cur];
    return marked.length ? marked : cur && !cur.up ? [cur] : [];
  };
  function remember() {
    undo.push(JSON.stringify(disk));
    if (undo.length > 50) undo.shift();
  }
  function enter(x) {
    const st = side[active];
    if (!x) return;
    if (x.up) {
      const from = st.path.pop();
      st.marks.clear();
      st.cur = items(active).findIndex(i => i.n === from);
    } else if (x.d) { st.path.push(x.n); st.marks.clear(); st.cur = 0; }
    else say(() => [x.n, L("The app would open or preview this file", "Aplikácia by tento súbor otvorila alebo ukázala")], 0);
  }
  function transfer(move) {
    const from = active, to = other(active), pick = chosen();
    const target = folder(to), taken = new Set(target.d.map(x => x.n));
    const go = pick.filter(x => !taken.has(x.n));
    if (!pick.length) return say(() => [L("Nothing selected", "Nič nie je označené"), L("Move to a file first", "Najprv prejdi na súbor")], 0);
    if (!go.length) return say(() => [L("Already there", "Už tam je"), L("The app would ask: overwrite, skip or rename", "Aplikácia by sa spýtala: prepísať alebo preskočiť")], 0);
    busy = true;
    const kb = go.reduce((a, x) => a + size(x), 0), where = disk[to].n + side[to].path.join("\\");
    const done = () => {
      remember();
      target.d.push(...JSON.parse(JSON.stringify(go)));
      if (move) { const src = folder(from); src.d = src.d.filter(x => !go.includes(x)); }
      side[from].marks.clear();
      go.forEach(x => fresh.add(to + x.n));
      busy = false;
      say(() => [move ? L("Moved", "Presunuté") : L("Copied and verified", "Skopírované a overené"), `${files(go.length)}, ${human(kb)} → ${where}`], 100);
      draw();
    };
    if (reduced) return done();
    const start = performance.now(), length = 900;
    (function frame(now) {
      const t = Math.max(0, Math.min(1, (now - start) / length));
      say(() => [move ? L("Moving…", "Presúvam…") : L("Copying…", "Kopírujem…"), `${human(Math.round(kb * t))} / ${human(kb)}`], t * 100);
      if (t < 1) requestAnimationFrame(frame); else done();
    })(start);
  }
  const CMD = {
    open: () => enter(items(active)[side[active].cur]),
    up: () => { if (side[active].path.length) enter({ up: true }); },
    mark: () => {
      const st = side[active], x = items(active)[st.cur];
      if (x && !x.up) st.marks.has(x.n) ? st.marks.delete(x.n) : st.marks.add(x.n);
      st.cur++;
    },
    copy: () => transfer(false),
    move: () => transfer(true),
    del: () => {
      const pick = chosen(), src = folder(active);
      if (!pick.length) return;
      remember();
      src.d = src.d.filter(x => !pick.includes(x));
      // the other panel may stand in a deleted folder only on its own drive, so its path stays valid
      side[active].marks.clear();
      say(() => [L("Moved to the Recycle Bin", "Presunuté do koša"), `${files(pick.length)}. ${L("Ctrl+Z brings it back here", "Ctrl+Z to tu vráti")}`], 0);
    },
    undo: () => {
      const last = undo.pop();
      if (!last) return say(() => [L("Nothing to undo", "Nie je čo vrátiť"), ""], 0);
      disk = JSON.parse(last);
      for (const s of ["left", "right"]) { // leave folders that no longer exist
        const st = side[s];
        st.marks.clear();
        while (st.path.length) { try { if (folder(s)?.d) break; } catch { /* a parent is gone */ } st.path.pop(); }
      }
      say(() => [L("Undone", "Vrátené späť"), L("Everything is as it was before", "Všetko je ako predtým")], 0);
    }
  };
  function run(cmd) {
    if (busy) return;
    CMD[cmd]();
    draw();
  }
  const KEYS = { Enter: "open", Backspace: "up", " ": "mark", Insert: "mark", F5: "copy", F6: "move", F8: "del", Delete: "del" };
  for (const s of ["left", "right"]) {
    const list = $(s).querySelector(".list");
    list.addEventListener("focus", () => { if (!busy && active !== s) { active = s; draw(); } });
    list.addEventListener("keydown", e => {
      const undoKey = (e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "z";
      if (!undoKey && (e.ctrlKey || e.metaKey || e.altKey || e.shiftKey)) return;
      const step = { ArrowDown: 1, ArrowUp: -1, PageDown: 7, PageUp: -7, Home: -999, End: 999 }[e.key];
      const cmd = undoKey ? "undo" : KEYS[e.key];
      if (!cmd && !step) return;
      e.preventDefault();
      if (busy) return;
      active = s;
      if (cmd) return run(cmd);
      side[s].cur += step;
      draw();
    });
    list.addEventListener("click", e => {
      const row = e.target.closest(".item");
      if (busy) return;
      active = s;
      if (row) {
        side[s].cur = +row.dataset.i;
        if (e.ctrlKey || e.metaKey) { CMD.mark(); side[s].cur = +row.dataset.i; }
        if (e.detail === 2) CMD.open(); // rows are redrawn, so dblclick would not arrive
      }
      draw();
    });
  }
  document.querySelectorAll("[data-cmd]").forEach(b => b.addEventListener("click", () => run(b.dataset.cmd)));

  openPage("copy");
  applyLang();
  syncThemeIcon();
  if (!reduced && !narrow.matches) startTour();

  /* ---------- Latest releases: version, size and direct links (stable and nightly) ---------- */
  fetch(`https://api.github.com/repos/${REPO}/releases?per_page=30`, { headers: { Accept: "application/vnd.github+json" } })
    .then(r => (r.ok ? r.json() : Promise.reject()))
    .then(list => {
      const asset = (rel, re) => rel && (rel.assets || []).find(a => re.test(a.name));
      const stable = list.find(r => !r.prerelease && !r.draft);
      const nightly = asset(list.find(r => r.prerelease && /-nightly\./.test(r.tag_name)), /-Setup\.exe$/i);
      const exe = asset(stable, /-Setup\.exe$/i);
      const zip = asset(stable, /-Portable\.zip$/i);
      if (stable) $("ver").textContent = stable.tag_name;
      const link = (sel, a) => { if (a) document.querySelectorAll(sel).forEach(el => { el.href = a.browser_download_url; }); };
      link("[data-dl]", exe);
      link("[data-zip]", zip);
      link("[data-nightly]", nightly);
      if (exe) $("size").textContent = `· ${(exe.size / 1048576).toFixed(0)} MB`;
    })
    .catch(() => { /* offline or rate-limited - links still point to the Releases page */ });
})();
