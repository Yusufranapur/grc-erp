/* G&R Enterprise — Firebase Cloud Messaging service worker (Web Push).
   Config is inlined (these are PUBLIC web values) so init is SYNCHRONOUS — a background push that
   wakes this worker finds onBackgroundMessage already registered (no async fetch race). */
importScripts("https://www.gstatic.com/firebasejs/10.12.2/firebase-app-compat.js");
importScripts("https://www.gstatic.com/firebasejs/10.12.2/firebase-messaging-compat.js");

firebase.initializeApp({
  apiKey: "AIzaSyDLPnDXXakZQrE726H9U_IbVhE8l57B3zc",
  authDomain: "gnr-enterprise.firebaseapp.com",
  projectId: "gnr-enterprise",
  storageBucket: "gnr-enterprise.firebasestorage.app",
  messagingSenderId: "539959812616",
  appId: "1:539959812616:web:efd03b8e9fa9ae320267bd",
});

const messaging = firebase.messaging();
messaging.onBackgroundMessage((payload) => {
  const d = (payload && payload.data) || {};
  self.registration.showNotification(d.title || "G&R Enterprise", {
    body: d.body || "",
    icon: "/images/brand/GR-icon-color.png",
    badge: "/images/brand/GR-icon-black.png",
    data: { url: d.url || "/" },
    tag: d.url || undefined,
    requireInteraction: false,
  });
});

self.addEventListener("install", () => self.skipWaiting());
self.addEventListener("activate", (e) => e.waitUntil(self.clients.claim()));

// Click → focus an open app tab (navigating it to the deep link) or open a new one.
self.addEventListener("notificationclick", (event) => {
  event.notification.close();
  const url = (event.notification.data && event.notification.data.url) || "/";
  event.waitUntil((async () => {
    const wins = await clients.matchAll({ type: "window", includeUncontrolled: true });
    for (const c of wins) { if ("focus" in c) { try { await c.focus(); if (c.navigate) await c.navigate(url); } catch (e) {} return; } }
    if (clients.openWindow) return clients.openWindow(url);
  })());
});
