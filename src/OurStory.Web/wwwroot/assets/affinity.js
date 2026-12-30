document.querySelectorAll('[data-answer-form]').forEach(function (form) {
    const target = '/affinity?talk=' + form.elements.namedItem('talk').value;
    const choices = Array.from(form.querySelectorAll('input[name="optionIndexes"]'));
    const textAnswer = form.querySelector('textarea[name="textAnswer"]');
    const fieldset = form.querySelector('fieldset');
    const error = form.querySelector('[data-answer-error]');
    const review = form.querySelector('.answer-check');
    const submit = form.querySelector('[type="submit"]');
    const summary = review.querySelector('[data-answer-summary]');
    let sending = false;
    let locked = false;

    function explain(message, check = false) {
        error.textContent = message;
        if (check) {
            const link = document.createElement('a');
            link.href = target;
            link.target = '_blank';
            link.rel = 'noopener';
            link.textContent = '查看当前答题状态';
            error.append(link);
        }
        error.hidden = false;
    }

    form.addEventListener('input', function () {
        if (locked) return;
        fieldset?.classList.remove('has-error');
        textAnswer?.classList.remove('has-error');
        error.hidden = true;
    });

    form.addEventListener('submit', function (event) {
        event.preventDefault();
        if (sending || locked || review.open) return;
        const answer = textAnswer ? textAnswer.value.trim() : choices.filter(choice => choice.checked)
            .map(choice => choice.closest('label').innerText.trim()).join('\n');
        if (!answer) {
            fieldset?.classList.add('has-error');
            textAnswer?.classList.add('has-error');
            explain('请先填写答案');
            (textAnswer || choices[0])?.focus();
            return;
        }
        summary.textContent = answer;
        review.showModal();
        window.storyLayers?.open(review, () => review.close(), submit);
    });
    submit.firstChild.textContent = '核对答案 ';
    review.addEventListener('close', () => {
        summary.textContent = '';
        window.storyLayers?.close(review);
    });
    review.querySelector('[data-answer-back]').addEventListener('click', () => review.close());
    review.querySelector('[data-answer-submit]').addEventListener('click', async () => {
        if (sending || locked || !review.open) return;
        const body = new FormData(form);
        sending = true;
        review.close();
        submit.disabled = true;
        if (textAnswer) textAnswer.readOnly = true;
        if (fieldset) fieldset.disabled = true;
        explain('正在提交…');
        const controller = new AbortController();
        const timer = setTimeout(() => controller.abort(), 25000);
        try {
            const response = await fetch(form.action, {
                method: 'POST', body, redirect: 'error', signal: controller.signal,
                headers: { 'X-Requested-With': 'XMLHttpRequest' }
            });
            if (!response.ok) throw new Error();
            const result = await response.json();
            if (result.status === 'Accepted' || result.status === 'AlreadyAnswered') {
                locked = true;
                window.location.replace(target);
            } else if (result.status === 'InvalidQuestion') {
                locked = true;
                explain('题目已更新，本次答案尚未提交。请先保留需要的文字，再查看新题。', true);
            } else if (result.status === 'InvalidAnswer') {
                explain('请按题型要求修改答案后再提交。');
            } else throw new Error();
        } catch (_) {
            explain('提交结果尚未确认。请先核对这道题的状态。', true);
        } finally {
            clearTimeout(timer);
            sending = false;
            submit.disabled = locked;
            if (textAnswer) textAnswer.readOnly = locked;
            if (fieldset) fieldset.disabled = locked;
        }
    });
});

document.querySelectorAll('.reveal-answers strong, .history-answer > p').forEach(function (answer, index) {
    answer.classList.add('answer-copy');

    var collapseHeight = parseFloat(getComputedStyle(answer).getPropertyValue('--answer-collapse-height'));
    if (!collapseHeight || answer.scrollHeight <= collapseHeight + 1) return;

    var answerId = answer.id || 'affinity-answer-' + index;
    answer.id = answerId;
    answer.classList.add('is-collapsible', 'is-collapsed');

    var button = document.createElement('button');
    button.type = 'button';
    button.className = 'answer-expand';
    button.setAttribute('aria-controls', answerId);
    button.setAttribute('aria-expanded', 'false');
    button.textContent = '展开全部 ↓';
    answer.insertAdjacentElement('afterend', button);

    button.addEventListener('click', function () {
        var collapsed = answer.classList.toggle('is-collapsed');
        button.setAttribute('aria-expanded', String(!collapsed));
        button.textContent = collapsed ? '展开全部 ↓' : '收起 ↑';
    });
});

function targetHistoryCard() {
    if (!window.location.hash) return null;

    var targetId;
    try {
        targetId = decodeURIComponent(window.location.hash.slice(1));
    } catch (_) {
        return null;
    }

    var target = document.getElementById(targetId);
    return target && target.classList.contains('history-card') ? target : null;
}

function positionTargetHistoryCard() {
    document.querySelectorAll('.history-card.is-target-highlight').forEach(function (card) {
        card.classList.remove('is-target-highlight');
    });

    var target = targetHistoryCard();
    if (!target) return;

    function startHighlight() {
        target.classList.add('is-target-highlight');
        target.addEventListener('animationend', function finishHighlight(event) {
            if (event.target !== target) return;
            target.classList.remove('is-target-highlight');
            target.removeEventListener('animationend', finishHighlight);
        });
    }

    var reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    var expectedTop = parseFloat(window.getComputedStyle(target).scrollMarginTop) || 0;
    var startedAt = window.performance.now();

    target.scrollIntoView({
        behavior: reduceMotion ? 'auto' : 'smooth',
        block: 'start'
    });

    function waitForPosition() {
        var top = target.getBoundingClientRect().top;
        var reachedTarget = Math.abs(top - expectedTop) <= 2;
        var stoppedWaiting = window.performance.now() - startedAt >= 2000;
        if (reachedTarget || stoppedWaiting) {
            startHighlight();
            return;
        }

        window.requestAnimationFrame(waitForPosition);
    }

    window.requestAnimationFrame(waitForPosition);
}

function scheduleTargetHistoryPosition() {
    var fontsReady = document.fonts ? document.fonts.ready : Promise.resolve();
    fontsReady.then(function () {
        window.requestAnimationFrame(function () {
            window.requestAnimationFrame(positionTargetHistoryCard);
        });
    });
}

scheduleTargetHistoryPosition();
window.addEventListener('hashchange', scheduleTargetHistoryPosition);
window.addEventListener('pageshow', function (event) {
    if (event.persisted) scheduleTargetHistoryPosition();
});

document.querySelectorAll('[data-waiting-id]').forEach(card => {
    let pending = false;
    const check = async () => {
        if (document.hidden || pending) return;
        pending = true;
        const controller = new AbortController();
        const timeout = setTimeout(() => controller.abort(), 12000);
        try {
            const response = await fetch('/affinity?handler=Revealed&id=' + card.dataset.waitingId, {
                cache: 'no-store', redirect: 'error', signal: controller.signal
            });
            if (response.ok && (await response.json()).revealed && !document.hidden) {
                location.replace('/affinity?talk=' + card.dataset.talk);
            }
        } catch {
            // 离线时保留当前回答，下一轮自动重试。
        } finally {
            clearTimeout(timeout);
            pending = false;
        }
    };
    document.addEventListener('visibilitychange', check);
    setInterval(check, 6000);
});
