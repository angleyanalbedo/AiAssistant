export type SkillSummary = {
  name: string;
  description: string;
  file: string;
};

type SkillManifest = {
  skills: SkillSummary[];
};

export type LoadedSkill = SkillSummary & {
  instructions: string;
};

function publicUrl(path: string): string {
  return new URL(path, document.baseURI).toString();
}

function isSafeRelativePath(path: string): boolean {
  const normalized = path.replaceAll("\\", "/");
  return Boolean(normalized) &&
    !normalized.startsWith("/") &&
    !normalized.includes(":") &&
    !normalized.split("/").includes("..");
}

export async function listSkills(): Promise<SkillSummary[]> {
  const response = await fetch(publicUrl("skills/index.json"), { cache: "no-store" });
  if (!response.ok)
    throw new Error(`Unable to load skills/index.json (${response.status})`);

  const manifest = await response.json() as SkillManifest;
  if (!Array.isArray(manifest.skills))
    throw new Error("skills/index.json must contain a skills array");

  return manifest.skills.filter((skill) =>
    typeof skill?.name === "string" &&
    Boolean(skill.name.trim()) &&
    typeof skill.description === "string" &&
    typeof skill.file === "string" &&
    isSafeRelativePath(skill.file)
  );
}

export async function loadSkill(name: string): Promise<LoadedSkill | undefined> {
  const skills = await listSkills();
  const skill = skills.find((candidate) =>
    candidate.name.localeCompare(name, undefined, { sensitivity: "accent" }) === 0
  );
  if (!skill) return undefined;

  const response = await fetch(publicUrl(`skills/${skill.file}`), { cache: "no-store" });
  if (!response.ok)
    throw new Error(`Unable to load skill ${skill.name} (${response.status})`);

  return { ...skill, instructions: await response.text() };
}
