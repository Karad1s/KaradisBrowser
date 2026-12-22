const input = document.getElementById('SearchInput');
const suggestionList = document.getElementById('SearchSuggestions');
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

    try {
        const bridge = await getHomeBridge();
        const url = bridge
            ? bridge.resolveSearchUrl(value)
            : `https://www.google.com/search?q=${encodeURIComponent(value)}`;
        window.location.href = url;
    } catch (error) {
        console.error("Не удалось выполнить поиск:", error);
    }
}

input.addEventListener("input", scheduleSuggestions);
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
        grid.innerHTML = '';

        sites.forEach(site => {
            const div = document.createElement('div');
            div.className = 'popularWeb';

            let domain = "";
            try {
                domain = new URL(site.url).hostname;
            } catch (e) { }

            const iconUrl = domain ? `https://www.google.com/s2/favicons?domain=${domain}&sz=64` : '';
            const displayTitle = site.title && site.title !== 'Без названия' ? site.title : domain;

            div.innerHTML = `
                <a href="${site.url}" style="display:flex; flex-direction:column; align-items:center; justify-content:center; width:100%; height:100%; text-decoration:none; color:inherit; padding:10px; box-sizing:border-box;">
                    <img src="${iconUrl}" style="width:32px; height:32px; border-radius:50%; margin-bottom:8px;" onerror="this.style.display='none'">
                    <span style="font-size:12px; text-align:center; display:-webkit-box; -webkit-line-clamp:2; -webkit-box-orient:vertical; overflow:hidden;">${displayTitle}</span>
                </a>
            `;
            grid.appendChild(div);
        });

        const emptySlots = 12 - sites.length;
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
startNetworkMonitor();