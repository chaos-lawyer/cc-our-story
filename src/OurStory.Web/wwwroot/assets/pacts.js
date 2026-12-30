// 无脚本时保留全部字段，后端始终根据分类决定哪些内容生效。
const editor = document.querySelector('[data-pact-write]');
if (editor) {
    const category = editor.elements.namedItem('category');
    const update = () => {
        for (const field of editor.querySelectorAll('[data-pact-field]')) {
            field.hidden = field.dataset.pactField !== category.value;
            const input = field.querySelector('input');
            input.disabled = field.hidden;
            input.required = !field.hidden && field.dataset.pactField === 'custom';
        }
    };
    category.addEventListener('change', update);
    window.addEventListener('pageshow', update);
    update();
}
