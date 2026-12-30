(() => {
  const players = document.querySelectorAll('.story-clips video');
  for (const player of players) {
    const message = player.nextElementSibling;
    player.addEventListener('error', () => { message.hidden = false; });
    player.addEventListener('play', () => {
      message.hidden = true;
      for (const other of players) if (other !== player) other.pause();
    });
  }
  window.addEventListener('pagehide', () => {
    for (const player of players) player.pause();
  });
})();
