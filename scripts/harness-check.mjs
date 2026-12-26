import fs from "node:fs";
import path from "node:path";

const root = process.cwd();
const errors = [];

function requireFile(relPath) {
  const full = path.join(root, relPath);
  if (!fs.existsSync(full)) {
    errors.push(`Missing required file: ${relPath}`);
    return null;
  }
  return fs.readFileSync(full, "utf8");
}

// 1. Verify required SDD specs, docs, Dockerfile, and CI workflow
const specs = [
  "specs/001-inverted-index-and-bm25.spec.md",
  "specs/002-trie-fuzzy-and-incremental-storage.spec.md",
  "specs/003-cli-api-and-benchmarks.spec.md",
  "specs/004-query-parser-watch-and-playground.spec.md",
  "specs/005-security-and-integrity-hardening.spec.md",
  "specs/006-desktop-ui-redesign.spec.md",
  "specs/007-smart-search-and-desktop-features.spec.md",
  "harness/traceability.json",
  "README.md",
  "docs/ARCHITECTURE.md",
  "docs/BENCHMARKS.md",
  "docs/GUIDE_PT_BR.md",
  "CHANGELOG.md",
  "Dockerfile",
  ".github/workflows/ci.yml",
  "LexiconSearch.sln"
];

for (const file of specs) {
  requireFile(file);
}

// 2. Enforce zero external NuGet packages and strict compiler settings in Lexicon.Core
const coreCsproj = requireFile("src/Lexicon.Core/Lexicon.Core.csproj");
if (coreCsproj !== null) {
  if (/<PackageReference\b/i.test(coreCsproj)) {
    errors.push("Lexicon.Core.csproj must have zero external NuGet PackageReference entries.");
  }
  if (!/<Nullable>enable<\/Nullable>/i.test(coreCsproj)) {
    errors.push("Lexicon.Core.csproj must enable nullable reference types.");
  }
  if (!/<TreatWarningsAsErrors>true<\/TreatWarningsAsErrors>/i.test(coreCsproj)) {
    errors.push("Lexicon.Core.csproj must set TreatWarningsAsErrors=true.");
  }
  if (!/<GenerateDocumentationFile>true<\/GenerateDocumentationFile>/i.test(coreCsproj)) {
    errors.push("Lexicon.Core.csproj must set GenerateDocumentationFile=true (CS1591).");
  }
}

// 3. Verify BENCHMARKS.md contains real measured data (no placeholder tokens)
const benchmarks = requireFile("docs/BENCHMARKS.md");
if (benchmarks !== null) {
  if (/\b(TBD|TODO|PLACEHOLDER)\b/i.test(benchmarks)) {
    errors.push("docs/BENCHMARKS.md contains placeholder text.");
  }
  for (const requiredToken of ["docs/s", "exact_latency_ms", "fuzzy_latency_ms", "trie_latency_ms"]) {
    if (!benchmarks.includes(requiredToken)) {
      errors.push(`docs/BENCHMARKS.md is missing expected metric token: ${requiredToken}`);
    }
  }
}

// 4. Verify API security headers and RootPath confinement
const apiProgram = requireFile("src/Lexicon.Api/Program.cs");
if (apiProgram !== null) {
  for (const requiredToken of ["X-Content-Type-Options", "Referrer-Policy", "Content-Security-Policy", "X-Frame-Options", "RootPath", "schema_version"]) {
    if (!apiProgram.includes(requiredToken)) {
      errors.push(`src/Lexicon.Api/Program.cs missing required hardening token: ${requiredToken}`);
    }
  }
}

// 5. Verify traceability JSON integrity
const traceabilityRaw = requireFile("harness/traceability.json");
if (traceabilityRaw !== null) {
  try {
    const data = JSON.parse(traceabilityRaw);
    if (data.schema_version !== 1 || !Array.isArray(data.mappings) || data.mappings.length < 13) {
      errors.push("harness/traceability.json must have schema_version=1 and at least 13 AC mappings.");
    }
  } catch (err) {
    errors.push(`Invalid JSON in harness/traceability.json: ${err.message}`);
  }
}

if (errors.length > 0) {
  console.error("HARNESS CHECK FAILED:");
  for (const e of errors) {
    console.error(`  - ${e}`);
  }
  process.exit(1);
}

console.log("HARNESS CHECK PASSED (specs, zero-dep core, benchmarks, API hardening, traceability).");
