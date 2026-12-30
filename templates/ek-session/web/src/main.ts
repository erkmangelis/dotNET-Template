import './style.css';

// A small client for the session protocol (docs/protocol.md). It connects, keeps the session's
//#if (UseExample)
// resume token, reconnects with it after a drop, and draws the dots sample.
//#else
// resume token, reconnects with it after a drop, and draws a state's dots list (the dots sample's
// shape): change draw() and the input keys for your game.
//#endif

interface Member {
  id: string;
  name: string;
}

interface Dot {
  id: string;
  x: number;
  y: number;
}

interface DotsState {
  dots?: Dot[];
}

/** The server's messages this page reads; docs/protocol.md lists every field. */
type ServerMessage = { seq?: number } & (
  | { type: 'welcome'; sessionId: string; token: string; resumed: boolean }
  | { type: 'joined'; room: string; members: Member[]; state?: DotsState | null }
  | { type: 'member-joined'; room: string; member: Member }
  | { type: 'member-left'; room: string; memberId: string }
  | { type: 'left'; room: string }
  | { type: 'state'; room: string; data?: DotsState | null }
  | { type: 'chat'; room: string; from: Member; text: string }
  | { type: 'server-closing'; retryAfterSeconds: number }
  | { type: 'error'; code: string; message: string }
  | { type: 'pong' | 'history' | 'direct' }
);

function element<T extends HTMLElement>(id: string): T {
  const found = document.getElementById(id);
  if (!found) {
    throw new Error(`#${id} is missing from index.html`);
  }

  return found as T;
}

const field = element<HTMLCanvasElement>('field');
const paint = field.getContext('2d')!;
const size = 100;

// A link such as /play/abc opens the page (the server sends index.html for it) with room abc filled in.
const linked = /^\/play\/([a-z0-9](?:[a-z0-9-]{0,30}[a-z0-9])?)$/.exec(location.pathname)?.[1];
if (linked) element<HTMLInputElement>('room').value = linked;

let socket: WebSocket | null = null;
let session: { id: string; token: string } | null = null;
let lastSeq = 0; // the last reliable message seen, sent back when resuming
let room: string | null = null;
let dots: Dot[] = [];
const members = new Map<string, string>();
let retry = 0;
let wanted = false;

function log(text: string, system = false): void {
  const item = document.createElement('li');
  item.textContent = text;
  if (system) item.className = 'system';
  element('log').append(item);
  item.scrollIntoView({ block: 'end' });
}

function status(text: string): void {
  element('status').textContent = text;
}

function send(message: object): void {
  if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

//#if (UseTokenAuth)
// Development only: the server hands out test tokens. A real client gets one from your identity provider.
async function accessToken(): Promise<string> {
  const name = element<HTMLInputElement>('name').value;
  const response = await fetch(`/dev/token?name=${encodeURIComponent(name)}`, { method: 'POST' });
  return ((await response.json()) as { token: string }).token;
}

async function connect(): Promise<void> {
  wanted = true;
  const token = await accessToken();
//#else
function connect(): void {
  wanted = true;
//#endif
  const url = new URL('/ws', location.href);
  url.protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
  socket = new WebSocket(url);
  status('Connecting...');
  socket.addEventListener('open', () => {
    send({
      type: 'hello',
      versions: [1],
      name: element<HTMLInputElement>('name').value,
//#if (UseTokenAuth)
      accessToken: token,
//#endif
      resume: session ? { token: session.token, lastSeq } : undefined,
    });
  });
  socket.addEventListener('message', (event: MessageEvent<string>) => receive(JSON.parse(event.data) as ServerMessage));
  socket.addEventListener('close', (event) => {
    enable(false);
    if (!wanted || event.code === 1008 || event.code === 4001) {
      status(`Closed (${event.code} ${event.reason}).`);
      return;
    }

    // Back off and try again with the same token, so the session and its rooms carry on.
    const wait = Math.min(1000 * 2 ** retry++, 10000);
    status(`Connection lost (${event.code}). Retrying in ${wait / 1000}s...`);
    setTimeout(() => void connect(), wait);
  });
}

function receive(message: ServerMessage): void {
  if (message.seq) lastSeq = message.seq;
  switch (message.type) {
    case 'welcome':
      retry = 0;
      session = { id: message.sessionId, token: message.token };
      status(`Connected as ${session.id}${message.resumed ? ' (resumed)' : ''}.`);
      enable(true);
      if (!message.resumed && room) send({ type: 'join', room });
      break;
    case 'joined':
      room = message.room;
      members.clear();
      for (const member of message.members) members.set(member.id, member.name);
      if (message.state) dots = message.state.dots ?? [];
      log(`You are in ${room} with ${members.size - 1} others.`, true);
      break;
    case 'member-joined':
      members.set(message.member.id, message.member.name);
      log(`${message.member.name} joined.`, true);
      break;
    case 'member-left':
      log(`${members.get(message.memberId) ?? 'Someone'} left.`, true);
      members.delete(message.memberId);
      break;
    case 'left':
      if (message.room === room) {
        room = null;
        dots = [];
      }
      break;
    case 'state':
      if (message.room === room) dots = message.data?.dots ?? [];
      break;
    case 'chat':
      log(`${message.from.name}: ${message.text}`);
      break;
    case 'server-closing':
      status(`The server is restarting. Back in about ${message.retryAfterSeconds}s.`);
      break;
    case 'error':
      log(`Error ${message.code}: ${message.message}`, true);
      break;
  }
}

function enable(on: boolean): void {
  for (const button of document.querySelectorAll<HTMLButtonElement>('#join button, #say button')) button.disabled = !on;
  element('connect-button').textContent = on ? 'Disconnect' : 'Connect';
}

function draw(): void {
  paint.clearRect(0, 0, field.width, field.height);
  const scale = field.width / size;
  for (const dot of dots) {
    const mine = dot.id === session?.id;
    paint.fillStyle = mine ? '#e0b04a' : '#4a90d9';
    paint.beginPath();
    paint.arc(dot.x * scale, dot.y * scale, mine ? 9 : 7, 0, Math.PI * 2);
    paint.fill();
    paint.fillStyle = getComputedStyle(document.body).color;
    paint.fillText(members.get(dot.id) ?? '', dot.x * scale + 11, dot.y * scale + 4);
  }

  requestAnimationFrame(draw);
}

// Inputs are sent when the direction changes, not every frame: the server keeps moving the dot.
const keys = new Set<string>();
let direction = '0,0';
function steer(): void {
  const dx = (keys.has('ArrowRight') || keys.has('d') ? 1 : 0) - (keys.has('ArrowLeft') || keys.has('a') ? 1 : 0);
  const dy = (keys.has('ArrowDown') || keys.has('s') ? 1 : 0) - (keys.has('ArrowUp') || keys.has('w') ? 1 : 0);
  if (`${dx},${dy}` !== direction && room) {
    direction = `${dx},${dy}`;
    send({ type: 'input', room, data: { dx, dy } });
  }
}

addEventListener('keydown', (event) => {
  if (event.target instanceof HTMLInputElement) return;
  keys.add(event.key.length === 1 ? event.key.toLowerCase() : event.key);
  steer();
});
addEventListener('keyup', (event) => {
  keys.delete(event.key.length === 1 ? event.key.toLowerCase() : event.key);
  steer();
});

element('connect').addEventListener('submit', (event) => {
  event.preventDefault();
  if (socket?.readyState === WebSocket.OPEN) {
    wanted = false;
    socket.close(1000, 'bye');
    session = null;
    room = null;
    dots = [];
  } else {
    void connect();
  }
});
element('join').addEventListener('submit', (event) => {
  event.preventDefault();
  const wantedRoom = element<HTMLInputElement>('room').value;
  if (room && room !== wantedRoom) send({ type: 'leave', room });
  send({ type: 'join', room: wantedRoom });
});
element('say').addEventListener('submit', (event) => {
  event.preventDefault();
  const text = element<HTMLInputElement>('text');
  if (room && text.value.trim()) send({ type: 'chat', room, text: text.value });
  text.value = '';
});

draw();
