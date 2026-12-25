import assert from "node:assert/strict";
import { describe, it } from "node:test";
import worker from "./worker.js";

function makeReq(path, init = {}) {
  return new Request(`https://stream-proxy.example.workers.dev${path}`, init);
}

const mockCtx = { waitUntil() {} };

describe("StreamHub Worker smoke & security tests", () => {
  it("returns healthy JSON with security headers on default route", async () => {
    const res = await worker.fetch(makeReq("/"), {}, mockCtx);
    assert.equal(res.status, 200);
    const body = await res.json();
    assert.equal(body.status, "healthy");
    assert.match(body.version, /^\d+\.\d+\.\d+$/);
  });

  it("handles CORS preflight OPTIONS", async () => {
    const res = await worker.fetch(makeReq("/api/catalog", { method: "OPTIONS" }), {}, mockCtx);
    assert.equal(res.status, 200);
    assert.ok(res.headers.get("Access-Control-Allow-Methods")?.includes("PUT"));
  });

  it("rejects admin audit endpoint without auth secret or bearer token", async () => {
    const res503 = await worker.fetch(makeReq("/api/admin/audit/devices"), {}, mockCtx);
    assert.equal(res503.status, 503);

    const res401 = await worker.fetch(makeReq("/api/admin/audit/devices"), {
      AUTH_SIGNING_SECRET: "test-signing-secret-1234567890",
    }, mockCtx);
    assert.equal(res401.status, 401);
    assert.equal(res401.headers.get("X-Content-Type-Options"), "nosniff");
    assert.equal(res401.headers.get("Referrer-Policy"), "no-referrer");
    assert.ok(res401.headers.get("Strict-Transport-Security")?.includes("max-age="));
  });

  it("rejects invalid device ID on /api/pair/session-check", async () => {
    const res = await worker.fetch(makeReq("/api/pair/session-check?deviceId=bad"), {}, mockCtx);
    assert.equal(res.status, 400);
    const body = await res.json();
    assert.equal(body.status, "REVOKED");
  });

  it("rejects /api/auth/unlock without AUTH_SIGNING_SECRET", async () => {
    const res = await worker.fetch(
      makeReq("/api/auth/unlock", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ code: "test", deviceId: "0123456789abcdef0123456789abcdef" }),
      }),
      {},
      mockCtx
    );
    assert.equal(res.status, 503);
  });

  it("handles TMDB proxy fail-closed when secret is missing or caller is unauthenticated", async () => {
    const resMissingAuth = await worker.fetch(makeReq("/api/tmdb/search/movie?query=dune"), {}, mockCtx);
    assert.equal(resMissingAuth.status, 503);

    const resUnauth = await worker.fetch(
      makeReq("/api/tmdb/search/movie?query=dune"),
      { AUTH_SIGNING_SECRET: "test-signing-secret-1234567890", TMDB_API_KEY: "dummy-key" },
      mockCtx
    );
    assert.equal(resUnauth.status, 401);

    const resGenreUnauth = await worker.fetch(
      makeReq("/api/tmdb/genre/movie/list"),
      { AUTH_SIGNING_SECRET: "test-signing-secret-1234567890", TMDB_API_KEY: "dummy-key" },
      mockCtx
    );
    assert.equal(resGenreUnauth.status, 401);
  });

  it("enforces REQUIRE_AUTH_FOR_MEDIA on catalog and stream routes when enabled", async () => {
    const strictEnv = {
      AUTH_SIGNING_SECRET: "test-signing-secret-1234567890",
      REQUIRE_AUTH_FOR_MEDIA: "true",
    };
    const resCat = await worker.fetch(makeReq("/api/catalog"), strictEnv, mockCtx);
    assert.equal(resCat.status, 401);

    const resStream = await worker.fetch(makeReq("/dl/sample.mkv"), strictEnv, mockCtx);
    assert.equal(resStream.status, 401);

    const resRevoke = await worker.fetch(
      makeReq("/api/admin/auth/revoke-token", { method: "POST" }),
      strictEnv,
      mockCtx
    );
    assert.equal(resRevoke.status, 401);

    const resManifest = await worker.fetch(makeReq("/api/catalog/manifest"), strictEnv, mockCtx);
    assert.equal(resManifest.status, 401);

    const resVersion = await worker.fetch(makeReq("/api/catalog/version"), strictEnv, mockCtx);
    assert.equal(resVersion.status, 401);

    const resTrending = await worker.fetch(makeReq("/api/search/trending"), strictEnv, mockCtx);
    assert.equal(resTrending.status, 401);

    const resBroadcast = await worker.fetch(makeReq("/api/broadcasts/latest"), strictEnv, mockCtx);
    assert.equal(resBroadcast.status, 401);

    const resUnknown = await worker.fetch(makeReq("/this-route-does-not-exist"), strictEnv, mockCtx);
    assert.equal(resUnknown.status, 404);
  });
});
