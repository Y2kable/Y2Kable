document.getElementById('login').addEventListener('submit', async event => {
  event.preventDefault();
  const button = event.target.querySelector('button');
  const message = document.getElementById('message');
  button.disabled = true; message.textContent = '';
  try {
    const response = await fetch('/portal/v1/login', {method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify({pin:document.getElementById('pin').value})});
    document.getElementById('pin').value = '';
    if (response.ok) { location.replace('/'); return; }
    const data = await response.json(); message.textContent = data.error || 'Could not connect. Try again.';
  } catch { message.textContent = 'Cannot reach Y2Kable. Try again.'; }
  finally { button.disabled = false; }
});
