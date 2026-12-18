// 「위키 흐름 한눈에 보기」(ai/wiki-flow.mdx) 쪽 전용 부품. 본문은 mdx 의 마크다운이고, 부품은 꾸밈과 그림만 맡는다.
// 앱 안 AI 가 읽는 매뉴얼 글(ManualLibrary)은 부품 줄(<Band>, </Band>, <Figure name="ask"> …)을 빼고 마크다운만 읽는다.
export { default as WikiFlow } from './WikiFlow.astro';
export { default as Band } from './Band.astro';
export { default as Figure } from './Figure.astro';
export { default as Steps } from './Steps.astro';
export { default as Three } from './Three.astro';
export { default as Col } from './Col.astro';
