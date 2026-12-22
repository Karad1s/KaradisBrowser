async function initHistory() {
    await CefSharp.BindObjectAsync("HistoryBridgeCStoJS");

    const pageSize = 50;
    const historyArea = document.querySelector('.history_aria');
    const emptyState = document.getElementById('empty-state');
    const emptyTitle = emptyState.querySelector('.empty-text');
    const emptyDescription = emptyState.querySelector('.empty-subtext');
    const searchInput = document.getElementById('search-input');
    const pagination = document.getElementById('history-pagination');
    const summary = document.getElementById('history-summary');
    const previousButton = document.getElementById('previous-page');
    const nextButton = document.getElementById('next-page');
    const errorMessage = document.getElementById('history-error');
    const clearButton = document.getElementById('delete');
    const dateFormatter = new Intl.DateTimeFormat(undefined, {
        dateStyle: 'short',
        timeStyle: 'short'
    });

    let currentPage = 0;
    let totalCount = 0;
    let requestVersion = 0;
    let isLoading = false;
    let searchTimeout = null;

    function updatePagination() {
        const pageCount = Math.ceil(totalCount / pageSize);
        pagination.hidden = totalCount === 0;
        previousButton.disabled = isLoading || currentPage === 0;
        nextButton.disabled = isLoading || currentPage + 1 >= pageCount;
    }

    function renderHistory(items) {
        historyArea.replaceChildren();

        if (!items || items.length === 0) {
            historyArea.style.display = 'none';
            emptyTitle.textContent = searchInput.value.trim()
                ? 'По запросу ничего не найдено'
                : 'История поиска пуста';
            emptyDescription.textContent = searchInput.value.trim()
                ? 'Измените поисковый запрос и попробуйте ещё раз.'
                : 'Здесь будут отображаться посещенные вами веб-страницы.';
            emptyState.style.display = 'flex';
            pagination.hidden = true;
            return;
        }

        emptyState.style.display = 'none';
        historyArea.style.display = 'flex';

        const fragment = document.createDocumentFragment();
        items.forEach(row => {
            const historyItem = document.createElement('div');
            historyItem.classList.add('history_item');

            const visitDate = row.VisitTime ? new Date(row.VisitTime) : null;
            const formattedDate = visitDate && !Number.isNaN(visitDate.getTime())
                ? dateFormatter.format(visitDate)
                : 'Неизвестно';

            const title = typeof row.title === 'string' && row.title.trim()
                ? row.title.trim()
                : 'Без названия';
            const url = typeof row.url === 'string' ? row.url : '';
            const left = document.createElement('div');
            left.className = 'history_item_left';

            const favicon = document.createElement('div');
            favicon.className = 'favicon-placeholder';
            favicon.textContent = '◎';

            const details = document.createElement('div');
            details.className = 'history_item_details';
            let safeUrl = null;
            try {
                const parsedUrl = new URL(url);
                if ((parsedUrl.protocol === 'http:' || parsedUrl.protocol === 'https:') &&
                    !parsedUrl.username && !parsedUrl.password) {
                    safeUrl = parsedUrl.href;
                }
            } catch {
                safeUrl = null;
            }

            const titleElement = safeUrl
                ? document.createElement('a')
                : document.createElement('span');
            titleElement.className = 'history_item_title';
            titleElement.textContent = title;
            titleElement.title = title;
            if (safeUrl) {
                titleElement.href = safeUrl;
                titleElement.target = '_blank';
                titleElement.rel = 'noopener noreferrer';
            }

            const urlElement = safeUrl
                ? document.createElement('a')
                : document.createElement('span');
            urlElement.className = 'history_item_url';
            urlElement.textContent = url;
            urlElement.title = url;
            if (safeUrl) {
                urlElement.href = safeUrl;
                urlElement.target = '_blank';
                urlElement.rel = 'noopener noreferrer';
            }

            details.append(titleElement, urlElement);
            left.append(favicon, details);

            const right = document.createElement('div');
            right.className = 'history_item_right';
            const date = document.createElement('span');
            date.className = 'history_item_date';
            date.textContent = formattedDate;

            const deleteBtn = document.createElement('button');
            deleteBtn.className = 'delete-single-btn';
            deleteBtn.type = 'button';
            deleteBtn.title = 'Удалить запись';
            deleteBtn.setAttribute('aria-label', 'Удалить запись');
            deleteBtn.textContent = '×';
            right.append(date, deleteBtn);
            historyItem.append(left, right);

            deleteBtn.addEventListener('click', async event => {
                event.preventDefault();
                if (deleteBtn.disabled) {
                    return;
                }

                deleteBtn.disabled = true;
                const animationDuration = window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 0 : 280;
                historyItem.style.opacity = '0';
                historyItem.style.transform = 'scale(0.95)';
                historyItem.style.transition = animationDuration === 0
                    ? 'none'
                    : `all ${animationDuration}ms cubic-bezier(0.16, 1, 0.3, 1)`;

                const deleteEntry = async () => {
                    try {
                        await HistoryBridgeCStoJS.deleteItem(url);
                        await loadHistory(currentPage);
                    } catch (error) {
                        showHistoryError(error);
                    }
                };

                if (animationDuration === 0) {
                    await deleteEntry();
                } else {
                    setTimeout(() => { void deleteEntry(); }, animationDuration);
                }
            });

            fragment.appendChild(historyItem);
        });

        historyArea.replaceChildren(fragment);
        const firstItem = currentPage * pageSize + 1;
        const lastItem = Math.min(firstItem + items.length - 1, totalCount);
        summary.textContent = `${firstItem}–${lastItem} из ${totalCount}`;
        pagination.hidden = false;
    }

    function showHistoryError(error) {
        console.error('Error loading history:', error);
        totalCount = 0;
        historyArea.style.display = 'none';
        emptyState.style.display = 'none';
        pagination.hidden = true;
        errorMessage.textContent = 'Не удалось загрузить историю. Попробуйте обновить страницу.';
        errorMessage.hidden = false;
    }

    async function loadHistory(pageNumber = 0) {
        const requestId = ++requestVersion;
        const query = searchInput.value.trim();
        isLoading = true;
        errorMessage.hidden = true;
        updatePagination();

        try {
            const jsonString = await HistoryBridgeCStoJS.getHistoryPage(query, pageNumber);
            if (requestId !== requestVersion) {
                return;
            }

            const result = JSON.parse(jsonString);
            if (!result ||
                !Array.isArray(result.Items) ||
                !Number.isFinite(Number(result.TotalCount)) ||
                Number(result.TotalCount) < 0) {
                throw new Error('Invalid history page response.');
            }

            totalCount = Number(result.TotalCount);
            const pageCount = Math.ceil(totalCount / pageSize);
            if (pageCount > 0 && pageNumber >= pageCount) {
                await loadHistory(pageCount - 1);
                return;
            }

            currentPage = pageNumber;
            renderHistory(result.Items);
        } catch (error) {
            if (requestId === requestVersion) {
                showHistoryError(error);
            }
        } finally {
            if (requestId === requestVersion) {
                isLoading = false;
                updatePagination();
            }
        }
    }

    previousButton.addEventListener('click', () => {
        if (!isLoading && currentPage > 0) {
            void loadHistory(currentPage - 1);
        }
    });

    nextButton.addEventListener('click', () => {
        if (!isLoading && (currentPage + 1) * pageSize < totalCount) {
            void loadHistory(currentPage + 1);
        }
    });

    searchInput.addEventListener('input', () => {
        requestVersion++;
        isLoading = true;
        updatePagination();
        clearTimeout(searchTimeout);
        searchTimeout = setTimeout(() => { void loadHistory(0); }, 250);
    });

    clearButton.addEventListener('click', async () => {
        if (!confirm('Вы уверены, что хотите полностью очистить историю поиска?')) {
            return;
        }

        clearButton.disabled = true;
        try {
            await HistoryBridgeCStoJS.clearHistoryAsync();
            await loadHistory(0);
        } catch (error) {
            showHistoryError(error);
        } finally {
            clearButton.disabled = false;
        }
    });

    await loadHistory(0);
}

initHistory().catch(error => console.error('Error initializing history:', error));
