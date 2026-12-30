// k6 load test for the session server: docs/load-testing.md.
//#if (UseExample)
// Each virtual user opens a session, joins one of a few rooms, steers its dot ten times a second
// and chats once a second, then leaves and starts again.
//#else
// Each virtual user opens a session, joins one of a few rooms and chats once a second, then leaves
// and starts again. Add your game's inputs where the chat timer is.
//#endif It measures how long a chat message takes
// to come back through the room, and counts any reliable message that went missing.
import { WebSocket } from "k6/websockets";
import { setInterval, setTimeout, clearInterval } from "k6/timers";
import { Counter, Rate, Trend } from "k6/metrics";

const base = __ENV.BASE_URL || "ws://localhost:8080";
const rooms = Number(__ENV.ROOMS || 5);
const seconds = Number(__ENV.SESSION_SECONDS || 10);

const chatLatency = new Trend("chat_latency", true);
const welcomed = new Rate("sessions_welcomed");
const gaps = new Counter("reliable_gaps");
const errors = new Counter("protocol_errors");
const states = new Counter("state_messages");

export const options = {
  vus: Number(__ENV.VUS || 20),
  duration: __ENV.DURATION || "30s",
  thresholds: {
    sessions_welcomed: ["rate>0.99"],
    chat_latency: ["p(95)<250"],
    reliable_gaps: ["count==0"],
    protocol_errors: ["count==0"],
  },
};

export default function () {
  const room = `load-${__VU % rooms}`;
  const ws = new WebSocket(`${base}/ws`);
  let lastSeq = 0;
  let joined = false;
  let gotWelcome = false;
  const timers = [];

  ws.onopen = () => {
//#if (UseTokenAuth)
    // One token for every virtual user: get it from your identity provider (or /dev/token in Development).
    ws.send(JSON.stringify({ type: "hello", versions: [1], name: `vu-${__VU}`, accessToken: __ENV.ACCESS_TOKEN }));
//#else
    ws.send(JSON.stringify({ type: "hello", versions: [1], name: `vu-${__VU}` }));
//#endif
  };

  ws.onmessage = (event) => {
    const message = JSON.parse(event.data);
    if (message.seq) {
      if (message.seq !== lastSeq + 1) gaps.add(1);
      lastSeq = message.seq;
    }

    switch (message.type) {
      case "welcome":
        gotWelcome = true;
        welcomed.add(true);
        ws.send(JSON.stringify({ type: "join", room }));
        break;
      case "joined":
        if (joined) break;
        joined = true;
//#if (UseExample)
        timers.push(setInterval(() => {
          const angle = Math.random() * Math.PI * 2;
          ws.send(JSON.stringify({ type: "input", room, data: { dx: round(Math.cos(angle)), dy: round(Math.sin(angle)) } }));
        }, 100));
//#endif
        timers.push(setInterval(() => {
          ws.send(JSON.stringify({ type: "chat", room, text: `t=${Date.now()} vu=${__VU}` }));
        }, 1000));
        timers.push(setTimeout(() => {
          timers.forEach(clearInterval);
          ws.close(1000);
        }, seconds * 1000));
        break;
      case "chat": {
        const [, sent, vu] = /^t=(\d+) vu=(\d+)$/.exec(message.text) ?? [];
        if (Number(vu) === __VU) chatLatency.add(Date.now() - Number(sent));
        break;
      }
      case "state":
        states.add(1);
        break;
      case "error":
        errors.add(1);
        console.warn(`error ${message.code}: ${message.message}`);
        break;
    }
  };

  ws.onclose = () => {
    if (!gotWelcome) welcomed.add(false);
    timers.forEach(clearInterval);
  };

  ws.onerror = (event) => console.error(`websocket error: ${event.error}`);
}

//#if (UseExample)
function round(value) {
  return Math.round(value * 100) / 100;
}
//#endif
