'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
test('retired catalogue databases and warmup schedulers are absent from Home',()=>{
 for(const name of ['openCatalogDatabase','ownCatalogDb','warmCatalogSnapshot','scheduleCatalogWarmup','scheduleStartupSync','readCatalogSnapshot','writeCatalogSnapshot','mergeStartupCatalog','saveStartupClient','refreshRestoredProposalCards','verifyStartupAccess'])assert.ok(!source.includes('function '+name+'('),name);
 for(const name of ['misioflix-search-catalog-v1','misioflix-own-catalog-v1','startupCatalogJob','retainedStartup','ownCatalogMemory','catalogFetchedAt'])assert.ok(!source.includes(name),name);
});
