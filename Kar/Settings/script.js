let settingsData = {};
let installedBrowsers = [];
let selectedImportBrowser = "";
let importInProgress = false;
let importTrigger = null;

async function init() {
    await CefSharp.BindObjectAsync("csharpSettingsBridge");
    
    try {

        const settingsJson = await csharpSettingsBridge.getSettings();
        settingsData = JSON.parse(settingsJson);
        console.log("Настройки получены из C#:", settingsData);

        const browserJson = await csharpSettingsBridge.getInstalledBrowsers();
        installedBrowsers = JSON.parse(browserJson);

        setupEventListeners();
        setupImportDialog();
        setupPasswordVaultPanel();
        showSelection('security');

    } catch (error) {
        console.error("Критическая ошибка инициализации моста:", error);
    }
}

function setupImportDialog() {
    const modal = document.getElementById('importModal');
    const startButton = document.getElementById('startImportBtn');

    document.addEventListener('change', event => {
        if (event.target.id === 'browserSelect' && event.target.value) {
            openImportDialog(event.target.value);
        }
    });

    document.getElementById('cancelImportBtn').addEventListener('click', closeImportDialog);
    document.getElementById('closeImportBtn').addEventListener('click', closeImportDialog);
    modal.addEventListener('click', event => {
        if (event.target === modal) {
            closeImportDialog();
        }
    });
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && modal.classList.contains('is-open')) {
            closeImportDialog();
        }
    });

    modal.querySelectorAll('.import-checkbox').forEach(checkbox => {
        checkbox.addEventListener('change', updateImportButton);
    });
    startButton.addEventListener('click', startImport);
}

function openImportDialog(browserName) {
    const modal = document.getElementById('importModal');
    selectedImportBrowser = browserName;
    importTrigger = document.getElementById('browserSelect');
    document.getElementById('selectedBrowserName').textContent = browserName;
    document.querySelectorAll('.import-checkbox').forEach(checkbox => {
        checkbox.checked = false;
    });
    document.getElementById('browserStatus').textContent = 'Проверяем...';
    document.getElementById('browserStatus').className = 'browser-status';
    setImportStatus('', 'info');
    modal.classList.add('is-open');
    modal.setAttribute('aria-hidden', 'false');
    document.body.classList.add('dialog-open');
    updateImportButton();
    document.getElementById('importHistory').focus();
    refreshBrowserStatus(browserName);
}

function closeImportDialog() {
    const modal = document.getElementById('importModal');
    modal.classList.remove('is-open');
    modal.setAttribute('aria-hidden', 'true');
    document.body.classList.remove('dialog-open');
    selectedImportBrowser = "";
    const browserSelect = document.getElementById('browserSelect');
    if (browserSelect) {
        browserSelect.value = "";
    }
    if (importTrigger) {
        importTrigger.focus();
        importTrigger = null;
    }
}

function setImportStatus(message, kind) {
    const status = document.getElementById('importStatus');
    status.textContent = message;
    status.dataset.kind = kind;
    status.hidden = !message;
}

function updateImportButton() {
    const hasSelection = Array.from(document.querySelectorAll('.import-checkbox'))
        .some(checkbox => checkbox.checked);
    const button = document.getElementById('startImportBtn');
    button.disabled = importInProgress || !selectedImportBrowser || !hasSelection;
    button.textContent = importInProgress ? 'Выполняется...' : 'Начать перенос';
}

async function refreshBrowserStatus(browserName) {
    const status = document.getElementById('browserStatus');
    try {
        const isRunning = await csharpSettingsBridge.isBrowserRunning(browserName);
        if (selectedImportBrowser !== browserName) {
            return;
        }

        status.textContent = isRunning ? 'Браузер запущен' : 'Браузер закрыт';
        status.className = isRunning ? 'browser-status is-running' : 'browser-status';
        if (isRunning) {
            setImportStatus(`Закройте ${browserName} перед началом переноса.`, 'warning');
        }
    } catch (error) {
        console.error('Не удалось проверить состояние браузера:', error);
        if (selectedImportBrowser === browserName) {
            status.textContent = 'Не удалось проверить';
            status.className = 'browser-status is-error';
            setImportStatus('Не удалось проверить, запущен ли исходный браузер.', 'error');
        }
    }
}

async function startImport() {
    if (importInProgress || !selectedImportBrowser) {
        return;
    }

    const options = {
        history: document.getElementById('importHistory').checked,
        bookmarks: document.getElementById('importBookmarks').checked,
        passwords: document.getElementById('importPasswords').checked,
        cookies: document.getElementById('importCookies').checked
    };
    if (!Object.values(options).some(Boolean)) {
        setImportStatus('Выберите хотя бы один тип данных для переноса.', 'warning');
        return;
    }

    importInProgress = true;
    updateImportButton();
    setImportStatus('Проверяем браузер и готовим перенос...', 'info');
    try {
        const isRunning = await csharpSettingsBridge.isBrowserRunning(selectedImportBrowser);
        if (isRunning) {
            document.getElementById('browserStatus').textContent = 'Браузер запущен';
            document.getElementById('browserStatus').className = 'browser-status is-running';
            setImportStatus(`Закройте ${selectedImportBrowser} перед началом переноса.`, 'warning');
            return;
        }

        const results = [];
        if (options.passwords) {
            results.push(await csharpSettingsBridge.importPasswordsFromCsv());
        }

        if (options.history || options.bookmarks) {
            results.push(await csharpSettingsBridge.importData(
                selectedImportBrowser,
                JSON.stringify({ ...options, passwords: false })
            ));
        }

        const result = results.join('\n');
        const kind = results.some(message => message.startsWith('Ошибка'))
            ? 'error'
            : results.some(message => message.startsWith('Предупреждение:')) ? 'warning'
            : 'success';
        setImportStatus(result, kind);
    } catch (error) {
        console.error('Ошибка при переносе данных:', error);
        setImportStatus(`Не удалось выполнить перенос: ${error.message || error}`, 'error');
    } finally {
        importInProgress = false;
        updateImportButton();
    }
}

function setupEventListeners() {
    // Sidebar navigation clicks
    document.getElementById('sidebar').addEventListener('click', (event) => {
        const item = event.target.closest('.menu-item');
        if (item) {
            const category = item.getAttribute('data-category');
            if (category && settingsData[category]) {
                showSelection(category);
                // Clear search bar on navigation
                document.getElementById('settings-search').value = '';
            }
        }
    });

    // Settings search bar filtering
    document.getElementById('settings-search').addEventListener('input', (e) => {
        const query = e.target.value.toLowerCase().trim();
        const items = document.querySelectorAll('.setting-item');
        
        items.forEach(item => {
            const labelText = item.querySelector('.setting-label').textContent.toLowerCase();
            if (labelText.includes(query)) {
                item.style.display = 'flex';
            } else {
                item.style.display = 'none';
            }
        });
    });
}

function setupPasswordVaultPanel() {
    document.getElementById('createPasswordVaultBtn').addEventListener('click', async () => {
        const passwordInput = document.getElementById('passwordVaultMasterPassword');
        const confirmInput = document.getElementById('passwordVaultConfirm');
        const password = passwordInput.value;
        if (password.length < 12) {
            setPasswordVaultStatus('Мастер-пароль должен содержать не менее 12 символов.', true);
            return;
        }
        if (password !== confirmInput.value) {
            setPasswordVaultStatus('Введённые мастер-пароли не совпадают.', true);
            confirmInput.focus();
            return;
        }

        try {
            const result = await csharpSettingsBridge.createPasswordVault(password);
            await refreshPasswordVaultStatus();
            setPasswordVaultStatus(result, result.startsWith('Ошибка'));
        } catch (error) {
            setPasswordVaultStatus(`Не удалось создать хранилище: ${error.message || error}`, true);
        } finally {
            passwordInput.value = '';
            confirmInput.value = '';
        }
    });

    document.getElementById('unlockPasswordVaultBtn').addEventListener('click', async () => {
        const passwordInput = document.getElementById('passwordVaultMasterPassword');
        const password = passwordInput.value;
        try {
            const result = await csharpSettingsBridge.unlockPasswordVault(password);
            await refreshPasswordVaultStatus();
            setPasswordVaultStatus(result, result.startsWith('Ошибка'));
        } catch (error) {
            setPasswordVaultStatus(`Не удалось разблокировать хранилище: ${error.message || error}`, true);
        } finally {
            passwordInput.value = '';
        }
    });

    document.getElementById('lockPasswordVaultBtn').addEventListener('click', async () => {
        try {
            const result = await csharpSettingsBridge.lockPasswordVault();
            await refreshPasswordVaultStatus();
            setPasswordVaultStatus(result, false);
        } catch (error) {
            setPasswordVaultStatus(`Не удалось заблокировать хранилище: ${error.message || error}`, true);
        }
    });
}

async function refreshPasswordVaultStatus() {
    try {
        const vault = JSON.parse(await csharpSettingsBridge.getPasswordVaultStatus());
        const exists = Boolean(vault.Exists);
        const unlocked = Boolean(vault.Unlocked);
        const masterInput = document.getElementById('passwordVaultMasterPassword');
        const masterLabel = document.getElementById('passwordVaultMasterLabel');
        const confirmLabel = document.getElementById('passwordVaultConfirmLabel');
        const confirmInput = document.getElementById('passwordVaultConfirm');
        const createButton = document.getElementById('createPasswordVaultBtn');
        const unlockButton = document.getElementById('unlockPasswordVaultBtn');
        const lockButton = document.getElementById('lockPasswordVaultBtn');

        masterInput.hidden = unlocked;
        masterLabel.hidden = unlocked;
        confirmLabel.hidden = exists || unlocked;
        confirmInput.hidden = exists || unlocked;
        createButton.hidden = exists || unlocked;
        unlockButton.hidden = !exists || unlocked;
        lockButton.hidden = !unlocked;

        if (unlocked) {
            setPasswordVaultStatus(`Хранилище разблокировано. Сохранено паролей: ${vault.CredentialCount}.`, false);
        } else if (exists) {
            setPasswordVaultStatus('Хранилище заблокировано. Введите мастер-пароль для доступа.', false);
        } else {
            setPasswordVaultStatus('Хранилище ещё не создано. Используйте длинную парольную фразу.', false);
        }
    } catch (error) {
        setPasswordVaultStatus(`Не удалось получить состояние хранилища: ${error.message || error}`, true);
    }
}

function setPasswordVaultStatus(message, isError) {
    const status = document.getElementById('passwordVaultStatus');
    status.textContent = message;
    status.dataset.kind = isError ? 'error' : 'info';
}

function showSelection(category) {
    const section = settingsData[category];
    if (!section) return;

    const titleElem = document.getElementById('section-title');
    const contentElem = document.getElementById('section-content');

    titleElem.textContent = section.title;
    contentElem.innerHTML = '';
    const vaultPanel = document.getElementById('passwordVaultPanel');
    vaultPanel.hidden = category !== 'passwords';
    if (category === 'passwords') {
        refreshPasswordVaultStatus();
    }

    if (typeof section.content === 'string') {
        const desc = document.createElement('div');
        desc.className = 'section-description';
        desc.textContent = section.content;
        contentElem.appendChild(desc);
    } else if (Array.isArray(section.content)) {
        section.content.forEach(item => {
            contentElem.appendChild(renderSingleSetting(item));
        });
    } else {
        contentElem.appendChild(renderSingleSetting(section.content));
    }

    // Update active visual state in sidebar
    document.querySelectorAll('.menu-item').forEach(item => {
        item.classList.toggle('active', item.getAttribute('data-category') === category);
    });
}

function renderSingleSetting(item) {
    const container = document.createElement('div');
    container.className = 'setting-item';

    const info = document.createElement('div');
    info.className = 'setting-info';

    const label = document.createElement('div');
    label.className = 'setting-label';
    label.textContent = item.label;
    info.appendChild(label);

    container.appendChild(info);

    let controlHtml = '';
    const optionsList = item.options || item.choise;

    if (optionsList) {
        const options = optionsList.map(opt =>
            `<option value="${opt}" ${opt === item.value ? 'selected' : ''}>${opt}</option>`
        ).join('');
        controlHtml = `<select id="${item.id}">${options}</select>`;
    } else if (item.type === 'toggle' || typeof item.value === 'boolean' || item.id.toLowerCase().includes('mode')) {
        controlHtml = `
            <label class="switch">
                <input type="checkbox" id="${item.id}" ${item.value ? 'checked' : ''}>
                <span class="slider"></span>
            </label>
        `;
    }else if(item.type === 'select'){
        const optionsHtml = installedBrowsers.map(b=> `<option value="${b}">${b}</option>`).join('');

        controlHtml = `<select id="browserSelect" ${installedBrowsers.length === 0 ? 'disabled' : ''}>
        <option value="">${installedBrowsers.length === 0 ? 'Поддерживаемые браузеры не найдены' : 'Выберите браузер...'}</option>
        ${optionsHtml}
        </select>`;
    }else if (item.value !== undefined) {
        controlHtml = `<input type="text" id="${item.id}" value="${item.value}">`;
    } 

    if (controlHtml !== '') {
        const controlWrapper = document.createElement('div');
        controlWrapper.innerHTML = controlHtml;

        const controlNode = controlWrapper.firstElementChild;
        container.appendChild(controlNode);
        if (item.type === 'select' && installedBrowsers.length === 0) {
            const hint = document.createElement('p');
            hint.className = 'setting-hint';
            hint.textContent = 'Найдены Chrome, Firefox или Microsoft Edge с локальным профилем.';
            info.appendChild(hint);
        }

        container.addEventListener('change', async (e) => {
            const target = e.target;
            if (target.type === 'checkbox') {
                item.value = target.checked;
            } else {
                item.value = target.value;
            }

            console.log(`Setting changed: ${item.id} -> ${item.value}`);

            try {
                const isSaved = await csharpSettingsBridge.saveSettings(JSON.stringify(settingsData));
                if (isSaved) {
                    console.log('Настройки успешно сохранены в C#!');
                } else {
                    console.error("ОШИБКА: C# вернул false при сохранении настроек.");
                }
            } catch (error) {
                console.error("СИСТЕМНАЯ ОШИБКА JS ПРИ СОХРАНЕНИИ:", error);
            }
        });
    } else {
        container.classList.add('info-only');
    }

    return container;
}

document.addEventListener("DOMContentLoaded", init);