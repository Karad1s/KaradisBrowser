const input = document.getElementById('SearchInput');
const suggestionList = document.getElementById('SearchSuggestions');
const searchError = document.getElementById('SearchError');
let suggestionTimer;
let suggestionRequestId = 0;
let suggestions = [];
let activeSuggestionIndex = -1;

async function getHomeBridge() {
    if (typeof CefSharp === "undefined" || typeof CefSharp.BindObjectAsync !== "function") {
        return null;
    }

    await CefSharp.BindObjectAsync("HomeBridgeCStoJS");
    return typeof HomeBridgeCStoJS === "undefined" ? null : HomeBridgeCStoJS;
}

function hideSuggestions() {
    suggestionRequestId++;
    suggestions = [];
    activeSuggestionIndex = -1;
    suggestionList.replaceChildren();
    suggestionList.hidden = true;
    input.setAttribute("aria-expanded", "false");
    input.removeAttribute("aria-activedescendant");
}

function renderSuggestions(items) {
    suggestions = items;
    activeSuggestionIndex = -1;
    suggestionList.replaceChildren();

    items.forEach((suggestion, index) => {
        const item = document.createElement("li");
        item.id = `search-suggestion-${index}`;
        item.setAttribute("role", "option");
        item.setAttribute("aria-selected", "false");
        item.textContent = suggestion;
        item.addEventListener("mousedown", event => event.preventDefault());
        item.addEventListener("click", () => {
            input.value = suggestion;
            hideSuggestions();
            submitSearch(suggestion);
        });
        suggestionList.appendChild(item);
    });

    suggestionList.hidden = items.length === 0;
    input.setAttribute("aria-expanded", String(items.length > 0));
}

function setActiveSuggestion(index) {
    if (suggestions.length === 0) {
        return;
    }

    activeSuggestionIndex = (index + suggestions.length) % suggestions.length;
    Array.from(suggestionList.children).forEach((item, itemIndex) => {
        const selected = itemIndex === activeSuggestionIndex;
        item.setAttribute("aria-selected", String(selected));
        if (selected) {
            input.setAttribute("aria-activedescendant", item.id);
        }
    });
}

function scheduleSuggestions() {
    clearTimeout(suggestionTimer);
    const query = input.value.trim();

    if (query.length < 2 || /^https?:\/\//i.test(query)) {
        hideSuggestions();
        return;
    }

    const requestId = ++suggestionRequestId;
    suggestionTimer = setTimeout(async () => {
        try {
            const bridge = await getHomeBridge();
            if (!bridge || requestId !== suggestionRequestId) {
                return;
            }

            const response = await bridge.getSearchSuggestions(query);
            if (requestId !== suggestionRequestId || input.value.trim() !== query) {
                return;
            }

            const items = JSON.parse(response);
            renderSuggestions(Array.isArray(items) ? items : []);
        } catch (error) {
            if (requestId === suggestionRequestId) {
                hideSuggestions();
            }
            console.error("Не удалось загрузить подсказки поиска:", error);
        }
    }, 180);
}

async function submitSearch(query) {
    const value = query.trim();
    if (!value) {
        return;
    }

    searchError.hidden = true;
    try {
        const bridge = await getHomeBridge();
        const url = bridge
            ? await bridge.resolveSearchUrl(value)
            : `https://www.google.com/search?q=${encodeURIComponent(value)}`;
        if (typeof url !== "string" || !url.trim()) {
            throw new Error("Система поиска вернула пустой адрес.");
        }
        window.location.assign(url);
    } catch (error) {
        console.error("Не удалось выполнить поиск:", error);
        searchError.textContent = "Не удалось выполнить поиск. Проверьте соединение и попробуйте ещё раз.";
        searchError.hidden = false;
    }
}

input.addEventListener("input", () => {
    searchError.hidden = true;
    scheduleSuggestions();
});
input.addEventListener("keydown", event => {
    if (event.key === "ArrowDown" && !suggestionList.hidden) {
        event.preventDefault();
        setActiveSuggestion(activeSuggestionIndex + 1);
    } else if (event.key === "ArrowUp" && !suggestionList.hidden) {
        event.preventDefault();
        setActiveSuggestion(activeSuggestionIndex <= 0 ? suggestions.length - 1 : activeSuggestionIndex - 1);
    } else if (event.key === "Escape") {
        hideSuggestions();
    } else if (event.key === "Enter") {
        event.preventDefault();
        const query = activeSuggestionIndex >= 0
            ? suggestions[activeSuggestionIndex]
            : input.value;
        hideSuggestions();
        submitSearch(query);
    }
});

document.addEventListener("pointerdown", event => {
    if (!event.target.closest(".SearchBar")) {
        hideSuggestions();
    }
});

// Загрузка популярных сайтов
async function loadPopularSites() {
    try {
        await CefSharp.BindObjectAsync("HistoryBridgeCStoJS");

        const jsonString = await HistoryBridgeCStoJS.getPopularSites(12);
        const sites = JSON.parse(jsonString);

        const grid = document.getElementById('PopularSitesGrid');
        grid.replaceChildren();
        let renderedCount = 0;
        sites.forEach(site => {
            let url;
            try {
                url = new URL(site.url);
            } catch {
                return;
            }
            if ((url.protocol !== "http:" && url.protocol !== "https:") ||
                url.username || url.password || renderedCount >= 12) {
                return;
            }

            const card = document.createElement('div');
            card.className = 'popularWeb';
            const link = document.createElement('a');
            link.className = 'PopularSiteLink';
            link.href = url.href;

            const titleText = site.title && site.title !== 'Без названия'
                ? site.title
                : url.hostname;
            const icon = document.createElement('span');
            icon.className = 'PopularSiteIcon';
            icon.setAttribute('aria-hidden', 'true');
            icon.textContent = titleText.trim().charAt(0).toUpperCase() || "•";

            const title = document.createElement('span');
            title.className = 'PopularSiteTitle';
            title.textContent = titleText;
            link.append(icon, title);
            card.appendChild(link);
            grid.appendChild(card);
            renderedCount++;
        });

        const emptySlots = 12 - renderedCount;
        for (let i = 0; i < emptySlots; i++) {
            const emptyDiv = document.createElement('div');
            emptyDiv.className = 'popularWeb';
            emptyDiv.style.opacity = '0.5';
            grid.appendChild(emptyDiv);
        }

    } catch (error) {
        console.error("Ошибка загрузки популярных сайтов:", error);
    }
}

let importedBookmarksOffset = 0;
let loadingImportedBookmarks = false;

async function loadImportedBookmarks() {
    const section = document.getElementById("ImportedBookmarksSection");
    const grid = document.getElementById("ImportedBookmarksGrid");
    const loadMore = document.getElementById("LoadMoreBookmarks");
    if (loadingImportedBookmarks) {
        return;
    }

    loadingImportedBookmarks = true;
    loadMore.disabled = true;
    try {
        const bridge = await getHomeBridge();
        if (!bridge) {
            return;
        }

        const result = await bridge.getImportedBookmarks(importedBookmarksOffset);
        const bookmarks = JSON.parse(result);
        bookmarks.forEach(bookmark => {
            let url;
            try {
                url = new URL(bookmark.url);
            } catch {
                return;
            }
            if (url.protocol !== "http:" && url.protocol !== "https:") {
                return;
            }

            const link = document.createElement("a");
            link.className = "ImportedBookmark";
            link.href = url.href;
            link.title = bookmark.title || url.hostname;

            const icon = document.createElement("span");
            icon.className = "ImportedBookmarkIcon";
            icon.setAttribute("aria-hidden", "true");
            icon.textContent = (bookmark.title || url.hostname).trim().charAt(0).toUpperCase() || "•";

            const title = document.createElement("span");
            title.className = "ImportedBookmarkTitle";
            title.textContent = bookmark.title || url.hostname;

            link.append(icon, title);
            grid.appendChild(link);
        });
        importedBookmarksOffset += bookmarks.length;
        loadMore.hidden = bookmarks.length < 50;
        section.hidden = grid.childElementCount === 0;
    } catch (error) {
        console.error("Не удалось загрузить закладки:", error);
    } finally {
        loadingImportedBookmarks = false;
        loadMore.disabled = false;
    }
}

document.getElementById("LoadMoreBookmarks").addEventListener("click", loadImportedBookmarks);

function updateNetworkSpeed(download, upload){
    const dlSpeed = document.getElementById('dlSpeed');
    const upSpeed = document.getElementById('upSpeed');
    if (!dlSpeed || !upSpeed){
        return;
    }

    dlSpeed.textContent = formatSpeed(download);
    upSpeed.textContent = formatSpeed(upload);
}

function formatSpeed(bytesPerSecond){
    if(bytesPerSecond<1024){
        return `${bytesPerSecond.toFixed(0)} B/s`;
    }
    if(bytesPerSecond<1024**2){
        return `${(bytesPerSecond/1024).toFixed(1)} KB/s`;
    }
    if(bytesPerSecond<102**3){
        return `${(bytesPerSecond/1024**2).toFixed(2)} MB/s`;
    }
    return `${(bytesPerSecond/1024**3).toFixed(2)} GB/s`
}

function startNetworkMonitor(){
    getHomeBridge().then(function(bridge){
        if (bridge) {
            bridge.startNetworkMonitor();
        }
    }).catch(function(error){
        console.error("Не удалось запустить монитор скорости:", error);
    })
}

loadPopularSites();
loadImportedBookmarks();
startNetworkMonitor();