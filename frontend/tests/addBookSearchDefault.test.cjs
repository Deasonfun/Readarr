const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');
const babel = require('@babel/core');

const root = path.resolve(__dirname, '../src');
function load(file, dependencies = {}) {
  const { code } = babel.transformSync(fs.readFileSync(path.join(root, file), 'utf8'), {
    configFile: false,
    babelrc: false,
    plugins: ['@babel/plugin-transform-react-jsx', '@babel/plugin-transform-modules-commonjs']
  });
  const exports = {};
  vm.runInNewContext(code, {
    exports,
    require(id) {
      if (Object.hasOwn(dependencies, id)) return dependencies[id];
      if (id === 'react' || id === 'prop-types') return require(id);
      if (id === 'Helpers/Props') return { kinds: { SUCCESS: 'success' } };
      if (id.endsWith('.css')) return {};
      if (id.startsWith('Utilities/String/')) return (value) => value;
      return id;
    }
  });
  return exports.default;
}
const Modal = load('Search/Book/AddNewBookModalContent.js');
const getNewAuthor = load('Utilities/Author/getNewAuthor.js');
const getNewBook = load('Utilities/Book/getNewBook.js', {
  'Utilities/Author/getNewAuthor': getNewAuthor
});
function checkbox(node) {
  if (!node || typeof node !== 'object') return null;
  if (node.props && node.props.name === 'searchForNewBook') return node;
  const children = node.props ? node.props.children : [];
  for (const child of Array.isArray(children) ? children : [children]) {
    const found = checkbox(child);
    if (found) return found;
  }
  return null;
}
function modal(onAddBookPress) {
  const instance = new Modal({
    bookTitle: 'Selected book', authorName: 'Selected author', images: [],
    isAdding: false, isExistingAuthor: false, isSmallScreen: false,
    onModalClose() {}, onAddBookPress
  });
  // Synchronous state adapter for exercising an unmounted React component.
  instance.setState = (update) => Object.assign(instance.state, update);
  return instance;
}

test('new add-book dialog renders the search checkbox checked', () => {
  const instance = modal(() => {});
  assert.equal(instance.state.searchForNewBook, true);
  assert.equal(checkbox(instance.render()).props.value, true);
});
test('Add forwards the default immediate-search choice', () => {
  let received;
  const instance = modal((search) => { received = search; });
  instance.onAddBookPress();
  assert.equal(received, true);
});
test('unchecking search is honored when adding', () => {
  let received;
  const instance = modal((search) => { received = search; });
  checkbox(instance.render()).props.onChange({ value: false });
  assert.equal(checkbox(instance.render()).props.value, false);
  instance.onAddBookPress();
  assert.equal(received, false);
});
test('immediate search is scoped to the selected book, not the author catalog', () => {
  const book = getNewBook({ author: {}, foreignBookId: 'selected' }, {
    monitor: 'none', monitorNewItems: 'none', searchForNewBook: true
  });
  assert.equal(book.addOptions.searchForNewBook, true);
  assert.equal(book.author.addOptions.searchForMissingBooks, false);
  assert.equal(book.author.addOptions.monitor, 'none');
  assert.equal(book.author.monitorNewItems, 'none');
  assert.equal(book.monitored, false);
});
test('non-dialog callers without a search choice still do not initiate downloads', () => {
  const book = getNewBook({ author: {} }, {});
  assert.equal(book.addOptions.searchForNewBook, false);
  assert.equal(book.author.addOptions.searchForMissingBooks, false);
});
