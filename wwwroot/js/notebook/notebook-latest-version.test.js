const { test, before } = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');
const esbuild = require('esbuild');

let withLatestVersion;
before(async () => {
  const built = await esbuild.build({ entryPoints: [path.join(__dirname, 'notebook-reconcile.js')], bundle: true, write: false, format: 'cjs' });
  const module = { exports: {} };
  new Function('module', 'exports', built.outputFiles[0].text)(module, module.exports);
  ({ withLatestVersion } = module.exports);
});

const refusal = (status, currentItem) => Object.assign(new Error('refused'), { status, currentItem });
const cardOf = () => ({ dataset: { noteId: 'n1', version: 'old' } });

test('an action on a card that a colleague changed is done on the newer version', async () => {
  const card = cardOf();
  const versions = [];
  const run = async (version) => { versions.push(version); if (version === 'old') throw refusal(409, { version: 'new' }); return 'done'; };

  assert.equal(await withLatestVersion(card, run, () => assert.fail('the answer already has the note')), 'done');
  assert.deepEqual(versions, ['old', 'new']);
  assert.equal(card.dataset.version, 'new');
});

test('it is tried again only once, and only for a changed note', async () => {
  let runs = 0;
  await assert.rejects(withLatestVersion(cardOf(), async () => { runs += 1; throw refusal(409); }, async () => ({ version: 'new' })), /refused/);
  assert.equal(runs, 2);

  runs = 0;
  await assert.rejects(withLatestVersion(cardOf(), async () => { runs += 1; throw refusal(403); }), /refused/);
  assert.equal(runs, 1);
});

test('quick actions on one note go one after the other, each on the version before it', async () => {
  const card = cardOf();
  const versions = [];
  const act = (next) => withLatestVersion(card, async (version) => {
    versions.push(version);
    await new Promise((resolve) => setTimeout(resolve, 10));
    return { item: { version: next } };
  });
  await Promise.all([act('v1'), act('v2'), act('v3')]);
  assert.deepEqual(versions, ['old', 'v1', 'v2']);
});
