// A small client for the session protocol (docs/protocol.md). It connects, keeps the session's
//#if (UseExample)
// resume token, reconnects with it after a drop, and draws the dots sample.
//#else
// resume token, reconnects with it after a drop, and draws a state's dots list (the dots sample's
// shape): change draw() and the input keys for your game.
//#endif
const $ = (id) => document.getElementById(id);
const field = $("field");
const paint = field.getContext("2d");
const size = 100;

let socket = null;
let session = null;          // { id, token }
let lastSeq = 0;             // the last reliable message seen, sent back when resuming
let room = null;
let dots = [];
const members = new Map();
let retry = 0;
let wanted = false;

function log(text, system = false) {
  const item = document.createElement("li");
  item.textContent = text;
  if (system) item.className = "system";
  $("log").append(item);
  item.scrollIntoView({ block: "end" });
}

function status(text) { $("status").textContent = text; }

function send(message) {
  if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

//#if (UseTokenAuth)
// Development only: the server hands out test tokens. A real client gets one from your identity provider.
async function accessToken() {
  const response = await fetch(`/dev/token?name=${encodeURIComponent($("name").value)}`, { method: "POST" });
  return (await response.json()).token;
}

async function connect() {
  wanted = true;
  const token = await accessToken();
//#else
function connect() {
  wanted = true;
//#endif
  const url = new URL("/ws", location.href);
  url.protocol = location.protocol === "https:" ? "wss:" : "ws:";
  socket = new WebSocket(url);
  status("Connecting...");
  socket.addEventListener("open", () => {
    send({
      type: "hello",
      versions: [1],
      name: $("name").value,
//#if (UseTokenAuth)
      accessToken: token,
//#endif
      resume: session ? { token: session.token, lastSeq } : undefined,
    });
  });
  socket.addEventListener("message", (event) => receive(JSON.parse(event.data)));
  socket.addEventListener("close", (event) => {
    enable(false);
    if (!wanted || event.code === 1008 || event.code === 4001) {
      status(`Closed (${event.code} ${event.reason}).`);
      return;
    }

    // Back off and try again with the same token, so the session and its rooms carry on.
    const wait = Math.min(1000 * 2 ** retry++, 10000);
    status(`Connection lost (${event.code}). Retrying in ${wait / 1000}s...`);
    setTimeout(connect, wait);
  });
}

function receive(message) {
  if (message.seq) lastSeq = message.seq;
  switch (message.type) {
    case "welcome":
      retry = 0;
      session = { id: message.sessionId, token: message.token };
      status(`Connected as ${session.id}${message.resumed ? " (resumed)" : ""}.`);
      enable(true);
      if (!message.resumed && room) send({ type: "join", room });
      break;
    case "joined":
      room = message.room;
      members.clear();
      for (const member of message.members) members.set(member.id, member.name);
      if (message.state) dots = message.state.dots ?? [];
      log(`You are in ${room} with ${members.size - 1} others.`, true);
      break;
    case "member-joined":
      members.set(message.member.id, message.member.name);
      log(`${message.member.name} joined.`, true);
      break;
    case "member-left":
      log(`${members.get(message.memberId) ?? "Someone"} left.`, true);
      members.delete(message.memberId);
      break;
    case "left":
      if (message.room === room) { room = null; dots = []; }
      break;
    case "state":
      if (message.room === room) dots = message.data?.dots ?? [];
      break;
    case "chat":
      log(`${message.from.name}: ${message.text}`);
      break;
    case "server-closing":
      status(`The server is restarting. Back in about ${message.retryAfterSeconds}s.`);
      break;
    case "error":
      log(`Error ${message.code}: ${message.message}`, true);
      break;
  }
}

function enable(on) {
  for (const button of document.querySelectorAll("#join button, #say button")) button.disabled = !on;
  $("connect-button").textContent = on ? "Disconnect" : "Connect";
}

function draw() {
  paint.clearRect(0, 0, field.width, field.height);
  const scale = field.width / size;
  for (const dot of dots) {
    const mine = dot.id === session?.id;
    paint.fillStyle = mine ? "#e0b04a" : "#4a90d9";
    paint.beginPath();
    paint.arc(dot.x * scale, dot.y * scale, mine ? 9 : 7, 0, Math.PI * 2);
    paint.fill();
    paint.fillStyle = getComputedStyle(document.body).color;
    paint.fillText(members.get(dot.id) ?? "", dot.x * scale + 11, dot.y * scale + 4);
  }

  requestAnimationFrame(draw);
}

// Inputs are sent when the direction changes, not every frame: the server keeps moving the dot.
const keys = new Set();
let direction = "0,0";
function steer() {
  const dx = (keys.has("ArrowRight") || keys.has("d") ? 1 : 0) - (keys.has("ArrowLeft") || keys.has("a") ? 1 : 0);
  const dy = (keys.has("ArrowDown") || keys.has("s") ? 1 : 0) - (keys.has("ArrowUp") || keys.has("w") ? 1 : 0);
  if (`${dx},${dy}` !== direction && room) {
    direction = `${dx},${dy}`;
    send({ type: "input", room, data: { dx, dy } });
  }
}

addEventListener("keydown", (event) => {
  if (event.target instanceof HTMLInputElement) return;
  keys.add(event.key.length === 1 ? event.key.toLowerCase() : event.key);
  steer();
});
addEventListener("keyup", (event) => {
  keys.delete(event.key.length === 1 ? event.key.toLowerCase() : event.key);
  steer();
});

$("connect").addEventListener("submit", (event) => {
  event.preventDefault();
  if (socket?.readyState === WebSocket.OPEN) {
    wanted = false;
    socket.close(1000, "bye");
    session = null;
    room = null;
    dots = [];
  } else {
    connect();
  }
});
$("join").addEventListener("submit", (event) => {
  event.preventDefault();
  if (room && room !== $("room").value) send({ type: "leave", room });
  send({ type: "join", room: $("room").value });
});
$("say").addEventListener("submit", (event) => {
  event.preventDefault();
  if (room && $("text").value.trim()) send({ type: "chat", room, text: $("text").value });
  $("text").value = "";
});

draw();
