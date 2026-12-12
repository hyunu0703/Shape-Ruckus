// Policy snapshot from OnlineNameRules and OnlineNameFilter; retain attribution below
// LDNOOBW selection/adaptations, CC BY 4.0: https://github.com/LDNOOBW/List-of-Dirty-Naughty-Obscene-and-Otherwise-Bad-Words
const parts = ["씨발","씨팔","씨벌","씨부랄","씨부럴","시팔","시벌","시부랄","시부럴","개새끼","개자식","개좆","계집년","니기미","뒤질래","딸딸이","또라이","미친새끼","병신","빠구리","사까시","섹스","쎅스","쌍놈","씹새끼","씹빨","씹알","씹창","씹팔","씹물","잡년","종간나","죽일년","쥐좆","좆","짱깨","쪽바리","창녀","포르노","화냥년","후레아들","후장","염병","옘병","지랄","개년","썅","염창","좇같","좃","자살해","야동","야애니","은꼴","강간","성폭행","성매매","조건만남","원조교제","성관계","성행위","성교","사정액","정액","음경","음핵","음란","음모노출","페니스","클리토리스","오르가즘","딜도","애널","항문섹","노출방","누드","fuck","shit","bitch","asshole","arsehole","assmunch","bastard","bollocks","blowjob","blow job","handjob","hand job","footjob","cocksucker","motherfucker","faggot","nigger","nigga","dildo","cumshot","cumming","creampie","cunnilingus","fellatio","ejaculat","masturbat","gangbang","gang bang","incest","hentai","horny","porn","pussy","orgasm","orgy","pedophil","paedophil","penis","vagina","clitoris","vulva","semen","sodomy","sodomiz","bestiality","beastiality","zoophil","necrophil","bondage","bdsm","bukkake","futanari","rimjob","butthole","bunghole","wank","whore","slut","jizz","titties","titty","sexcam","sexchat","livesex","cybersex","sexual","sexy","threesome","fisting","dominatrix","femdom","strapon","strap on","upskirt","naked","nudity","nudes"];
const words = ["시발","미친","보지","자지","자위","불알","씹","근친","변태","고자","거유","유두","성기","에로","호로","암캐","야사","ㅅㅂ","ㅆㅂ","ㅂㅅ","ㅈㄹ","ㅅㅅ","ass","arse","anal","anus","cock","cocks","dick","cum","cunt","sex","tit","tits","boob","boobs","rape","rapist","nude","milf","fag","smut","twat","erotic"];

const initials = 'ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ';
const vowels = 'ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ';
const trueFinals = 'ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ';
export const isHangul = c => /^[\uac00-\ud7a3\u1100-\u1112\u1161-\u1175\u11a8-\u11c2\u3131-\u3163]$/.test(c);
function key(value, substitutions = false, decompose = false) {
  let result = '';
  for (let c of value.normalize(decompose ? 'NFKD' : 'NFKC').toLowerCase()) {
    const n = c.charCodeAt(0);
    if (decompose && n >= 0x1100 && n <= 0x1112) c = initials[n - 0x1100];
    else if (decompose && n >= 0x1161 && n <= 0x1175) c = vowels[n - 0x1161];
    else if (decompose && n >= 0x11a8 && n <= 0x11c2) c = trueFinals[n - 0x11a8];
    if (substitutions) c = ({'0':'o','1':'i','3':'e','4':'a','5':'s','7':'t','@':'a','$':'s','!':'i'})[c] ?? c;
    if (/[\p{L}\p{Nd}]/u.test(c)) result += c;
  }
  return result;
}
const partKeys = parts.map(v => key(v));
const wordKeys = new Set(words.map(v => key(v)));
const jamoParts = parts.map(v => key(v, false, true));
const jamoWords = new Set(words.map(v => key(v, false, true)));
const trimDigits = v => v.replace(/^[0-9]+|[0-9]+$/g, '');
export function blocked(value) {
  for (const substitutions of [false, true]) {
    const k = key(value, substitutions);
    if (partKeys.some(p => k.includes(p)) || wordKeys.has(trimDigits(k))) return true;
    let token = '', previousGroup = 0;
    for (const c of value.normalize('NFKC') + ' ') {
      const group = /^[a-zA-Z0-9]$/.test(c) ? 1 : isHangul(c) ? 2 : 0;
      if (group === 0 || (previousGroup !== 0 && previousGroup !== group)) {
        if (wordKeys.has(key(trimDigits(token), substitutions))) return true;
        token = '';
      }
      if (group !== 0) token += c;
      previousGroup = group;
    }
  }
  let run = '';
  for (const c of value + '가') {
    if (isHangul(c) && !/^[\uac00-\ud7a3]$/.test(c)) run += c;
    else if (/[\p{L}\p{Nd}]/u.test(c)) {
      const k = key(run, false, true);
      if (jamoWords.has(k) || jamoParts.some(p => k.includes(p))) return true;
      run = '';
    }
  }
  return false;
}
export function validateNickname(input) {
  if (typeof input !== 'string' || !input.isWellFormed() ||
      [...input].some(c => !/^[a-zA-Z0-9]$/.test(c) && !isHangul(c))) return null;
  const display = input.normalize('NFC');
  if (display.length < 1 || display.length > 12 || blocked(display)) return null;
  return { display, key: Buffer.from(display.toUpperCase(), 'utf8').toString('base64url') };
}
