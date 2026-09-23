import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { webcrypto, createHash } from 'node:crypto';

const origin = 'https://facade.example';
const encode = value => Buffer.from(JSON.stringify(value)).toString('base64url');
const decode = value => JSON.parse(Buffer.from(value, 'base64url'));
const hash = value => createHash('sha256').update(value).digest('base64url');
const source = readFileSync(new URL('../src/PopulationDataFacade.Api/Swagger/test-auth.js', import.meta.url), 'utf8');
function client() {
    const window = { addEventListener() {} };
    runInNewContext(source, { window, document: { addEventListener() {} },
        location: { origin }, crypto: webcrypto, TextEncoder, TextDecoder, URL, btoa, atob,
        setTimeout: () => 1, clearTimeout() {} });
    return window.fhirSwagger;
}
async function credentials(changes = {}) {
    const pair = await webcrypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
    const privateJwk = await webcrypto.subtle.exportKey('jwk', pair.privateKey);
    const publicJwk = { crv: privateJwk.crv, kty: privateJwk.kty, x: privateJwk.x, y: privateJwk.y };
    const claims = { iss: 'https://helseid-sts.test.nhn.no', aud: 'nhn:population-data-facade',
        scope: 'nhn:population-data-facade/read', exp: Math.floor(Date.now() / 1000) + 300,
        cnf: { jkt: hash(JSON.stringify(publicJwk)) }, ...changes };
    const accessToken = `${encode({ alg: 'RS256', typ: 'at+jwt' })}.${encode(claims)}.synthetic-signature`;
    return { bundle: { origin, accessToken, privateJwk }, publicKey: pair.publicKey };
}
test('each request has a valid ES256 proof bound to method, canonical URL and token, with a unique jti', async () => {
    const api = client();
    const { bundle, publicKey } = await credentials();
    await api.connect(JSON.stringify(bundle));
    const original = { method: 'POST', url: `${origin}/fhir/Observation/_search?code=example`, headers: { Accept: 'application/fhir+json' } };
    const first = await api.authorize(original);
    const second = await api.authorize(original);
    assert.equal(original.headers.Authorization, undefined);
    assert.equal(original.headers.DPoP, undefined);
    assert.equal(first.headers.Authorization, `DPoP ${bundle.accessToken}`);
    const [header, payload, signature] = first.headers.DPoP.split('.');
    const claims = decode(payload);
    assert.equal(decode(header).typ, 'dpop+jwt');
    assert.equal(decode(header).jwk.d, undefined);
    assert.equal(claims.htm, 'POST');
    assert.equal(claims.htu, `${origin}/fhir/Observation/_search`);
    assert.equal(claims.ath, hash(bundle.accessToken));
    assert.notEqual(claims.jti, decode(second.headers.DPoP.split('.')[1]).jti);
    assert.equal(first.redirect, 'error');
    assert.equal(await webcrypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, publicKey,
        Buffer.from(signature, 'base64url'), Buffer.from(`${header}.${payload}`)), true);
});
test('disconnected clients can read docs but cannot execute FHIR requests', async () => {
    const api = client();
    await api.authorize({ method: 'GET', url: `${origin}/swagger/v1/swagger.json` });
    await assert.rejects(api.authorize({ method: 'GET', url: `${origin}/fhir/metadata` }), /Connect/);
    const { bundle } = await credentials();
    await api.connect(JSON.stringify(bundle));
    api.disconnect();
    await assert.rejects(api.authorize({ method: 'GET', url: `${origin}/fhir/metadata` }), /Connect/);
});
test('credentials cannot escape to another origin or a non-API path', async () => {
    const api = client();
    const { bundle } = await credentials();
    await api.connect(JSON.stringify(bundle));
    for (const url of ['https://evil.example/fhir/metadata', 'http://facade.example/fhir/metadata',
        `${origin}/swagger/../admin`, 'https://user:password@facade.example/fhir/metadata']) {
        await assert.rejects(api.authorize({ method: 'GET', url }));
    }
});
test('expired, excessively long, wrong audience, wrong issuer, wrong scope and unbound tokens are rejected', async () => {
    for (const changes of [{ exp: 1 }, { exp: Math.floor(Date.now() / 1000) + 3600 },
        { aud: 'other' }, { iss: 'https://helseid-sts.nhn.no' }, { scope: 'other' }, { cnf: { jkt: 'other' } }]) {
        const api = client();
        const { bundle } = await credentials(changes);
        await assert.rejects(api.connect(JSON.stringify(bundle)), /invalid or expired/);
    }
});
