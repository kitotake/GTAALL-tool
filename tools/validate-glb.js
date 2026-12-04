// Valide avec le validateur officiel du Khronos tous les .glb d'un dossier (défaut : /tmp/models_out).
// Installation : npm install gltf-validator   —   Usage : node validate-glb.js [dossier]
// Pour produire les fichiers à valider : GTAALL_KEEP_MODELS=/tmp/models_out dotnet run -c Release --project tests/GtaAll.Viewer.Tests
const fs = require('fs');
const validator = require('gltf-validator');
const dir = process.argv[2] || '/tmp/models_out';

(async () => {
  let ok = 0, bad = 0;
  for (const f of fs.readdirSync(dir).filter(n => n.endsWith('.glb'))) {
    const bytes = new Uint8Array(fs.readFileSync(`${dir}/${f}`));
    const report = await validator.validateBytes(bytes, { uri: f });
    const issues = report.issues;
    if (issues.numErrors === 0 && issues.numWarnings === 0) ok++;
    else { bad++; console.log(f, 'erreurs', issues.numErrors, 'avertissements', issues.numWarnings, JSON.stringify(issues.messages.slice(0, 4))); }
  }
  console.log(`validateur glTF (Khronos) : ${ok} GLB sans erreur ni avertissement, ${bad} avec problèmes`);
  process.exit(bad === 0 ? 0 : 1);
})();
