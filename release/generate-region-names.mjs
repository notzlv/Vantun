/** Update country labels only; no network or user-profile access. From the repo:
 * node release/generate-region-names.mjs --write (omit --write to verify).
 * Node full ICU, CLDR 48.0. Inputs: the supported flag codes and CLDR region names.
 * Data and attribution: release/licenses/LICENSE-CLDR.txt.
 */
import {readFileSync, writeFileSync, renameSync, unlinkSync} from 'node:fs';
import {fileURLToPath} from 'node:url';
const read = (p) => readFileSync(p, 'utf8');
const file = (rel) => fileURLToPath(new URL('../' + rel, import.meta.url));
const write = process.argv[2] === '--write';
if (process.versions.cldr !== '48.0') throw Error('Use a full-ICU Node build with CLDR 48.0 (generated with Node 26.15.1, ICU 78.3).');
const codes = /const string Codes = "([^"]+)"/.exec(read(file('Services/FlagData.cs')))[1].trim().split(/\s+/).sort();
if (new Set(codes).size !== codes.length || codes.some(c => !/^[a-z]{2}$/.test(c))) throw Error('Invalid flag code inventory');
const xml = s => s.replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;');
const start='  <!-- BEGIN CLDR 48.0 region labels (release/generate-region-names.mjs) -->', end='  <!-- END CLDR region labels -->';
for (const [target, source] of [['en-US','en'],['ru-RU','ru'],['zh-CN','zh-Hans']]) {
  if (!Intl.DisplayNames.supportedLocalesOf([source]).length) throw Error('Missing locale: '+source);
  const names = new Intl.DisplayNames([source], {type:'region', style:'long', fallback:'none'});
  const p = file('Strings/'+target+'/Resources.resw'), original=read(p), nl=original.match(/\r*\n/)[0];
  const missing=[];
  const lines=codes.map(c => {
    const code=c.toUpperCase(), display=names.of(code);
    if (!display) missing.push(code);
    return '  <data name="RegionName_'+code+'" xml:space="preserve"><value>'+xml(display ?? code)+'</value></data>';
  });
  const block = [start,...lines,end,''].join(nl);
  const first=original.indexOf(start), last=original.indexOf(end), insertion=original.indexOf('  <data name="Dash_Country.Text"');
  if(insertion<0 || (first<0)!==(last<0) || (first>=0 && last<first)) throw Error('Invalid insertion point: '+p);
  const next=first>=0 ? original.slice(0,first)+block+original.slice(last+end.length+nl.length) : original.slice(0,insertion)+block+original.slice(insertion);
  if(next!==original) {
    if(!write) throw Error('Region table out of date: '+target);
    const tmp=p+'.region-'+process.pid;
    try {
      writeFileSync(tmp,next,{encoding:'utf8',flag:'wx'});
      if (read(p)!==original) throw Error('Resources changed concurrently; retry.');
      renameSync(tmp,p);
    } finally { try {unlinkSync(tmp);} catch(e) {if(e.code!=='ENOENT') throw e;} }
  }
  console.log(target+': '+codes.length+' keys; unlocalized flag codes: '+missing.join(', '));
}