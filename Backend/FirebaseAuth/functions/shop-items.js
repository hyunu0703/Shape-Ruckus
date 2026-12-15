// Prices are authoritative here; keep the display prices in MainMenuShop.Purchase.cs in sync.
// Expression_21_Smile is the free default face, so it is not for sale.
const characters = ['Character_Circle', 'Character_Triangle', 'Character_Square'];
const expressions = [
  'Expression_01_Smirk', 'Expression_02_Pucker', 'Expression_03_Surprised', 'Expression_04_Angry',
  'Expression_05_Neutral', 'Expression_06_Sleepy', 'Expression_07_SideEye', 'Expression_08_Sad',
  'Expression_09_Anxious', 'Expression_10_WinkKiss', 'Expression_11_Content', 'Expression_12_Deadpan',
  'Expression_13_SideGlance', 'Expression_14_FangedGrin', 'Expression_15_Shocked', 'Expression_16_Flustered',
  'Expression_17_Dazed', 'Expression_18_UneasyGrin', 'Expression_19_Confused', 'Expression_20_Suspicious'
];

export const shopItems = new Map([
  ...characters.map(id => [id, { currency: 'gems', price: 200 }]),
  ...expressions.map(id => [id, { currency: 'coins', price: 100 }])
]);
