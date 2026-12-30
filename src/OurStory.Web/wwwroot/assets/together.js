(() => {
  const vote = document.querySelector('.tg-vote');
  const habit = document.querySelector('.tg-form');
  function sync() {
    if (vote) {
      const boxes = [...vote.querySelectorAll('input[name=choices]')];
      const count = boxes.filter(box => box.checked).length;
      vote.querySelector('[data-picks]').textContent = '已选 ' + count + ' / 3';
      vote.querySelector('button[type=submit]').disabled = count !== 3;
      for (const box of boxes) box.disabled = count === 3 && !box.checked;
    }
    if (habit) {
      const value = habit.elements.period.value;
      habit.elements.target.max = { Day: 12, Week: 7, Month: 28 }[value];
    }
  }
  vote?.addEventListener('change', sync);
  habit?.addEventListener('change', sync);
  window.addEventListener('pageshow', sync);
  sync();
})();
