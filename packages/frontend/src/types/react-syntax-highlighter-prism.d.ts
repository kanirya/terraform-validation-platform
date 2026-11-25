// Ambient declarations for react-syntax-highlighter Prism submodules that are
// not covered by @types/react-syntax-highlighter (languages and prism styles).
declare module 'react-syntax-highlighter/dist/esm/languages/prism/hcl' {
  const lang: any;
  export default lang;
}
declare module 'react-syntax-highlighter/dist/esm/languages/prism/json' {
  const lang: any;
  export default lang;
}
declare module 'react-syntax-highlighter/dist/esm/languages/prism/yaml' {
  const lang: any;
  export default lang;
}
declare module 'react-syntax-highlighter/dist/esm/languages/prism/bash' {
  const lang: any;
  export default lang;
}
declare module 'react-syntax-highlighter/dist/esm/styles/prism' {
  import type { CSSProperties } from 'react';
  export const oneDark: { [key: string]: CSSProperties };
  const styles: { [key: string]: { [key: string]: CSSProperties } };
  export default styles;
}
